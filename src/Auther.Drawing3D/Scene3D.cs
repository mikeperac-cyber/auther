using System.Numerics;
using System.Text.Json;

namespace Auther.Drawing3D;

public sealed record Node3D(
    string Id,
    string Label,
    string Description,
    string Primitive, // "box" | "cylinder" | "sphere"
    Vector3 Position,
    Vector3 Scale,
    Vector3 ExplodeOffset,
    Vector4 Color,
    Mesh3D Mesh);

public sealed record Scene3D(
    string Id,
    string Title,
    string Subtitle,
    IReadOnlyList<Node3D> Nodes);

/// <summary>
/// Loads built-in DaVinci studio presets OR parses declarative AI-generated JSON 3D scene specs on demand.
/// </summary>
public static class DynamicSceneLoader
{
    public static IReadOnlyList<string> BuiltInPresetIds =>
        ["turbofan_engine", "neural_network", "gpu_pipeline", "solar_system"];

    public static Scene3D LoadPreset(string presetId) => presetId.Trim().ToLowerInvariant() switch
    {
        "neural_network" => BuildNeuralNetworkScene(),
        "gpu_pipeline" => BuildGpuPipelineScene(),
        "solar_system" => BuildSolarSystemScene(),
        _ => BuildTurbofanEngineScene()
    };

    public static Scene3D ParseFromJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        // Model-supplied JSON may put any value kind in any field: read each one defensively so a wrong
        // type falls back to its default instead of throwing.
        if (root.ValueKind != JsonValueKind.Object) return LoadPreset("turbofan_engine");
        var id = ReadString(root, "id", "custom_scene");
        var title = ReadString(root, "title", "3D Explainer");
        var subtitle = ReadString(root, "subtitle", string.Empty);

        var nodes = new List<Node3D>();
        if (root.TryGetProperty("parts", out var partsEl) && partsEl.ValueKind == JsonValueKind.Array)
        {
            var idx = 0;
            foreach (var part in partsEl.EnumerateArray())
            {
                idx++;
                if (part.ValueKind != JsonValueKind.Object) continue;
                var partId = ReadString(part, "id", $"part_{idx}");
                var label = ReadString(part, "label", partId);
                var desc = ReadString(part, "description", string.Empty);
                var prim = ReadString(part, "primitive", "box").Trim().ToLowerInvariant();
                var pos = ReadVec3(part, "position", Vector3.Zero);
                var scale = ReadVec3(part, "scale", Vector3.One);
                var explode = ReadVec3(part, "explode_offset", new Vector3(0, idx * 0.25f, 0));
                var color = ParseHexRgba(ReadString(part, "color", "#CBD5E1"));
                var mesh = BuildMeshForPrimitive(prim, scale);
                nodes.Add(new Node3D(partId, label, desc, prim, pos, scale, explode, color, mesh));
            }
        }

        return nodes.Count > 0 ? new Scene3D(id, title, subtitle, nodes) : LoadPreset("turbofan_engine");
    }

    private static Mesh3D BuildMeshForPrimitive(string prim, Vector3 scale) => prim switch
    {
        "cylinder" => MeshBuilder.CreateCylinder(MathF.Max(0.1f, scale.X * 0.5f), MathF.Max(0.1f, scale.Y)),
        "sphere" => MeshBuilder.CreateSphere(MathF.Max(0.1f, scale.X * 0.5f)),
        _ => MeshBuilder.CreateBox(MathF.Max(0.1f, scale.X), MathF.Max(0.1f, scale.Y), MathF.Max(0.1f, scale.Z))
    };

    private static Scene3D BuildTurbofanEngineScene() => new(
        "turbofan_engine",
        "Turbofan Jet Engine",
        "Bypass airflow, multi-stage compression, combustion, and turbine exhaust",
        [
            MakeNode("intake", "Intake Fan", "Draws high-volume bypass air and feeds the core compressor.", "cylinder", new(-1.4f, 0, 0), new(1.6f, 0.4f, 1.6f), new(-0.9f, 0, 0), "#93C5FD"),
            MakeNode("compressor", "Axial Compressor", "Compresses core air to 30x atmospheric pressure.", "cylinder", new(-0.4f, 0, 0), new(1.0f, 0.9f, 1.0f), new(-0.3f, 0.3f, 0), "#CBD5E1"),
            MakeNode("combustor", "Combustion Chamber", "Mixes atomized fuel with compressed air for continuous ignition.", "cylinder", new(0.55f, 0, 0), new(0.95f, 0.7f, 0.95f), new(0.3f, 0.45f, 0), "#FDBA74"),
            MakeNode("turbine", "Exhaust Turbine", "Extracts rotational energy to drive the front fan shaft.", "cylinder", new(1.45f, 0, 0), new(1.1f, 0.6f, 1.1f), new(0.95f, 0, 0), "#FCA5A5")
        ]);

    private static Scene3D BuildNeuralNetworkScene() => new(
        "neural_network",
        "Transformer Attention Stack",
        "Token embeddings flowing through multi-head self-attention and FFN blocks",
        [
            MakeNode("embed", "Token Embeddings", "Projects discrete token IDs into dense vector space.", "box", new(-1.6f, 0, 0), new(0.45f, 1.6f, 1.2f), new(-0.8f, 0, 0), "#A5B4FC"),
            MakeNode("qkv", "Q / K / V Projections", "Splits residual stream into Query, Key, and Value heads.", "box", new(-0.5f, 0, 0), new(0.55f, 1.7f, 1.3f), new(-0.2f, 0.35f, 0), "#6EE7B7"),
            MakeNode("attn", "Scaled Dot-Product Attention", "Computes contextual token weights across sequence positions.", "box", new(0.55f, 0, 0), new(0.55f, 1.7f, 1.3f), new(0.35f, 0.5f, 0), "#FDE68A"),
            MakeNode("ffn", "Feed-Forward MLP", "Applies nonlinear feature expansion and projection.", "box", new(1.6f, 0, 0), new(0.5f, 1.5f, 1.2f), new(0.9f, 0, 0), "#F9A8D4")
        ]);

    private static Scene3D BuildGpuPipelineScene() => new(
        "gpu_pipeline",
        "Direct3D11 DaVinci Pipeline",
        "Vertex shading, rasterization, ink-and-seam pixel pass, and swapchain present",
        [
            MakeNode("ia", "Input Assembler", "Streams Vertex3D buffers and triangle indices.", "box", new(-1.5f, 0, 0), new(0.6f, 0.9f, 0.9f), new(-0.7f, 0, 0), "#93C5FD"),
            MakeNode("vs", "Vertex Shader", "Transforms meshes into clip space with WorldViewProj.", "box", new(-0.5f, 0, 0), new(0.6f, 1.1f, 1.0f), new(-0.2f, 0.4f, 0), "#C4B5FD"),
            MakeNode("ps", "DaVinci Ink Pixel Shader", "Computes studio wrap lighting, Fresnel edges, and screen-space seams.", "box", new(0.55f, 0, 0), new(0.7f, 1.2f, 1.1f), new(0.35f, 0.55f, 0), "#FDBA74"),
            MakeNode("om", "SwapChain Present", "Blends studio shadows and presents to WinUI SwapChainPanel.", "box", new(1.6f, 0, 0), new(0.6f, 0.95f, 0.95f), new(0.85f, 0, 0), "#86EFAC")
        ]);

    private static Scene3D BuildSolarSystemScene() => new(
        "solar_system",
        "Inner Orbital Mechanics",
        "Gravitational well and planetary orbital spacing",
        [
            MakeNode("sun", "Sun", "G-type main-sequence star holding 99.86% of system mass.", "sphere", new(0, 0, 0), new(1.1f, 1.1f, 1.1f), new(0, 0.2f, 0), "#FDE047"),
            MakeNode("earth", "Earth", "1 AU habitable-zone terrestrial planet.", "sphere", new(1.4f, 0, 0.4f), new(0.45f, 0.45f, 0.45f), new(0.5f, 0.3f, 0.3f), "#60A5FA"),
            MakeNode("mars", "Mars", "1.52 AU iron-oxide desert world.", "sphere", new(-1.8f, 0, -0.5f), new(0.35f, 0.35f, 0.35f), new(-0.6f, 0.25f, -0.3f), "#F87171")
        ]);

    private static Node3D MakeNode(
        string id, string label, string desc, string prim,
        Vector3 pos, Vector3 scale, Vector3 explode, string hex) =>
        new(id, label, desc, prim, pos, scale, explode, ParseHexRgba(hex), BuildMeshForPrimitive(prim, scale));

    /// <summary>String property of an object, or the fallback when missing, non-string, empty or whitespace.</summary>
    private static string ReadString(JsonElement obj, string prop, string fallback)
    {
        if (obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String && el.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
            return s;
        return fallback;
    }

    private static Vector3 ReadVec3(JsonElement obj, string prop, Vector3 fallback)
    {
        if (!obj.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Array) return fallback;
        var arr = el.EnumerateArray().ToList();
        if (arr.Count < 3 ||
            !arr[0].TryGetDouble(out var x) || !arr[1].TryGetDouble(out var y) || !arr[2].TryGetDouble(out var z))
            return fallback;
        var v = new Vector3((float)x, (float)y, (float)z);
        return float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) ? v : fallback;
    }

    private static Vector4 ParseHexRgba(string? hex)
    {
        var clean = (hex ?? "#CBD5E1").TrimStart('#');
        if (clean.Length == 6 &&
            byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
            byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
            byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return new Vector4(r / 255f, g / 255f, b / 255f, 1f);
        }
        return new Vector4(0.8f, 0.84f, 0.88f, 1f);
    }
}
