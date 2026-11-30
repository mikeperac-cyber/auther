using System.Numerics;
using System.Runtime.InteropServices;

namespace Auther.Drawing3D;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vertex3D(Vector3 Position, Vector3 Normal, Vector2 UV);

public sealed record Mesh3D(IReadOnlyList<Vertex3D> Vertices, IReadOnlyList<uint> Indices);

/// <summary>Catmull-Rom spline evaluator for smooth organic 3D curves and extruded profiles.</summary>
public static class CatmullRomCurve
{
    public static IReadOnlyList<Vector3> Sample(IReadOnlyList<Vector3> controlPoints, int subdivisionsPerSegment = 8)
    {
        if (controlPoints.Count < 2) return controlPoints.ToList();
        subdivisionsPerSegment = Math.Max(1, subdivisionsPerSegment);
        var result = new List<Vector3>();

        for (var i = 0; i < controlPoints.Count - 1; i++)
        {
            var p0 = controlPoints[Math.Max(0, i - 1)];
            var p1 = controlPoints[i];
            var p2 = controlPoints[i + 1];
            var p3 = controlPoints[Math.Min(controlPoints.Count - 1, i + 2)];

            for (var s = 0; s < subdivisionsPerSegment; s++)
            {
                var t = s / (float)subdivisionsPerSegment;
                result.Add(Evaluate(p0, p1, p2, p3, t));
            }
        }
        result.Add(controlPoints[^1]);
        return result;
    }

    public static Vector3 Evaluate(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
    {
        var t2 = t * t;
        var t3 = t2 * t;
        return 0.5f * (
            (2f * p1) +
            (-p0 + p2) * t +
            (2f * p0 - 5f * p1 + 4f * p2 - p3) * t2 +
            (-p0 + 3f * p1 - 3f * p2 + p3) * t3);
    }
}

/// <summary>2D polygon ear-clipping triangulation for arbitrary extruded 3D shapes.</summary>
public static class EarClipping
{
    public static IReadOnlyList<int> Triangulate(IReadOnlyList<Vector2> polygon)
    {
        var n = polygon.Count;
        if (n < 3) return [];

        var indices = Enumerable.Range(0, n).ToList();
        if (SignedArea(polygon) < 0) indices.Reverse();

        var triangles = new List<int>((n - 2) * 3);
        var guard = 0;
        while (indices.Count > 3 && guard++ < n * n)
        {
            var earFound = false;
            for (var i = 0; i < indices.Count; i++)
            {
                var prev = indices[(i - 1 + indices.Count) % indices.Count];
                var curr = indices[i];
                var next = indices[(i + 1) % indices.Count];

                var a = polygon[prev];
                var b = polygon[curr];
                var c = polygon[next];
                if (Cross(b - a, c - a) <= 0) continue;

                var containsOther = false;
                foreach (var other in indices)
                {
                    if (other == prev || other == curr || other == next) continue;
                    if (PointInTriangle(polygon[other], a, b, c))
                    {
                        containsOther = true;
                        break;
                    }
                }
                if (containsOther) continue;

                triangles.Add(prev);
                triangles.Add(curr);
                triangles.Add(next);
                indices.RemoveAt(i);
                earFound = true;
                break;
            }
            if (!earFound) break;
        }

        if (indices.Count == 3)
        {
            triangles.Add(indices[0]);
            triangles.Add(indices[1]);
            triangles.Add(indices[2]);
        }
        return triangles;
    }

    private static float SignedArea(IReadOnlyList<Vector2> pts)
    {
        float sum = 0;
        for (var i = 0; i < pts.Count; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            sum += (a.X * b.Y - b.X * a.Y);
        }
        return sum * 0.5f;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        var c1 = Cross(b - a, p - a);
        var c2 = Cross(c - b, p - b);
        var c3 = Cross(a - c, p - c);
        return c1 >= 0 && c2 >= 0 && c3 >= 0;
    }
}

/// <summary>Procedural 3D mesh builders (box, cylinder, sphere, torus) for DaVinci studio scenes.</summary>
public static class MeshBuilder
{
    public static Mesh3D CreateBox(float sx = 1f, float sy = 1f, float sz = 1f)
    {
        var hx = sx * 0.5f;
        var hy = sy * 0.5f;
        var hz = sz * 0.5f;
        var verts = new List<Vertex3D>(24);
        var idx = new List<uint>(36);

        void AddFace(Vector3 n, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
        {
            var b = (uint)verts.Count;
            verts.Add(new Vertex3D(p0, n, new Vector2(0, 1)));
            verts.Add(new Vertex3D(p1, n, new Vector2(1, 1)));
            verts.Add(new Vertex3D(p2, n, new Vector2(1, 0)));
            verts.Add(new Vertex3D(p3, n, new Vector2(0, 0)));
            idx.AddRange([b, b + 1, b + 2, b, b + 2, b + 3]);
        }

        AddFace(Vector3.UnitZ, new(-hx, -hy, hz), new(hx, -hy, hz), new(hx, hy, hz), new(-hx, hy, hz));
        AddFace(-Vector3.UnitZ, new(hx, -hy, -hz), new(-hx, -hy, -hz), new(-hx, hy, -hz), new(hx, hy, -hz));
        AddFace(Vector3.UnitY, new(-hx, hy, hz), new(hx, hy, hz), new(hx, hy, -hz), new(-hx, hy, -hz));
        AddFace(-Vector3.UnitY, new(-hx, -hy, -hz), new(hx, -hy, -hz), new(hx, -hy, hz), new(-hx, -hy, hz));
        AddFace(Vector3.UnitX, new(hx, -hy, hz), new(hx, -hy, -hz), new(hx, hy, -hz), new(hx, hy, hz));
        AddFace(-Vector3.UnitX, new(-hx, -hy, -hz), new(-hx, -hy, hz), new(-hx, hy, hz), new(-hx, hy, -hz));

        return new Mesh3D(verts, idx);
    }

    public static Mesh3D CreateCylinder(float radius = 0.5f, float height = 1.0f, int segments = 24)
    {
        segments = Math.Max(6, segments);
        var verts = new List<Vertex3D>();
        var idx = new List<uint>();
        var hy = height * 0.5f;

        for (var i = 0; i <= segments; i++)
        {
            var u = i / (float)segments;
            var angle = u * MathF.PI * 2f;
            var nx = MathF.Cos(angle);
            var nz = MathF.Sin(angle);
            var n = new Vector3(nx, 0, nz);
            verts.Add(new Vertex3D(new Vector3(nx * radius, -hy, nz * radius), n, new Vector2(u, 1)));
            verts.Add(new Vertex3D(new Vector3(nx * radius, hy, nz * radius), n, new Vector2(u, 0)));
        }

        for (uint i = 0; i < segments; i++)
        {
            var b = i * 2;
            idx.AddRange([b, b + 1, b + 3, b, b + 3, b + 2]);
        }
        return new Mesh3D(verts, idx);
    }

    public static Mesh3D CreateSphere(float radius = 0.5f, int stacks = 14, int slices = 22)
    {
        var verts = new List<Vertex3D>();
        var idx = new List<uint>();
        for (var i = 0; i <= stacks; i++)
        {
            var v = i / (float)stacks;
            var phi = v * MathF.PI;
            for (var j = 0; j <= slices; j++)
            {
                var u = j / (float)slices;
                var theta = u * MathF.PI * 2f;
                var nx = MathF.Sin(phi) * MathF.Cos(theta);
                var ny = MathF.Cos(phi);
                var nz = MathF.Sin(phi) * MathF.Sin(theta);
                verts.Add(new Vertex3D(new Vector3(nx, ny, nz) * radius, new Vector3(nx, ny, nz), new Vector2(u, v)));
            }
        }
        var stride = (uint)(slices + 1);
        for (uint i = 0; i < stacks; i++)
        {
            for (uint j = 0; j < slices; j++)
            {
                var a = i * stride + j;
                var b = a + 1;
                var c = a + stride;
                var d = c + 1;
                idx.AddRange([a, c, b, b, c, d]);
            }
        }
        return new Mesh3D(verts, idx);
    }
}
