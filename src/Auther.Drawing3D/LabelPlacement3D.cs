using System.Numerics;

namespace Auther.Drawing3D;

public sealed record ProjectedLabel2D(
    string NodeId,
    string Text,
    float AnchorX,
    float AnchorY,
    float LabelX,
    float LabelY,
    bool IsVisible);

/// <summary>Projects 3D part anchors to 2D viewport coordinates and resolves label overlaps.</summary>
public static class LabelPlacement3D
{
    public static IReadOnlyList<ProjectedLabel2D> ProjectAndResolve(
        Scene3D scene,
        Matrix4x4 viewProj,
        float viewportWidth,
        float viewportHeight,
        float explodeAmount = 0f,
        float minVerticalSpacing = 28f)
    {
        var raw = new List<ProjectedLabel2D>(scene.Nodes.Count);
        foreach (var node in scene.Nodes)
        {
            var world = node.Position + node.ExplodeOffset * Math.Clamp(explodeAmount, 0f, 1f);
            var clip = Vector4.Transform(new Vector4(world, 1f), viewProj);
            if (clip.W <= 0.001f)
            {
                raw.Add(new ProjectedLabel2D(node.Id, node.Label, 0, 0, 0, 0, false));
                continue;
            }
            var ndcX = clip.X / clip.W;
            var ndcY = clip.Y / clip.W;
            var sx = (ndcX * 0.5f + 0.5f) * viewportWidth;
            var sy = (1f - (ndcY * 0.5f + 0.5f)) * viewportHeight;
            raw.Add(new ProjectedLabel2D(node.Id, node.Label, sx, sy, sx + 18f, sy - 18f, true));
        }

        // Resolve vertical collisions among visible labels, tracked by position rather than NodeId:
        // model-supplied scenes may repeat an id and each label must keep its own text.
        var visible = Enumerable.Range(0, raw.Count).Where(i => raw[i].IsVisible).OrderBy(i => raw[i].LabelY).ToList();
        float lastY = float.NegativeInfinity;
        foreach (var i in visible)
        {
            var item = raw[i];
            var y = item.LabelY;
            if (y - lastY < minVerticalSpacing)
                y = lastY + minVerticalSpacing;
            y = Math.Clamp(y, 14f, Math.Max(14f, viewportHeight - 26f));
            lastY = y;
            raw[i] = item with { LabelY = y };
        }

        return raw;
    }
}
