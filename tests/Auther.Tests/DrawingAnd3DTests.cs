using System.Numerics;
using Auther.Contracts;
using Auther.Drawing;
using Auther.Drawing3D;
using Xunit;

namespace Auther.Tests;

public sealed class DrawingAnd3DTests
{
    [Fact]
    public void DisplayDipRect_UsesWindowScaleNotEachDisplaysScale()
    {
        // One overlay window spans both monitors and XAML lays it out at the window's single scale.
        var secondary = new DisplayInfo("SECONDARY", 1920, 0, 1920, 1080, 1.0, false);

        var r = ScreenPenMath.DisplayDipRect(secondary, unionMinX: 0, unionMinY: 0, windowScale: 1.5);

        Assert.Equal(1280, r.X, 3);   // 1280 DIP * 1.5 = physical x 1920, the secondary's left edge
        Assert.Equal(0, r.Y, 3);
        Assert.Equal(1280, r.Width, 3);
        Assert.Equal(720, r.Height, 3);
    }

    [Fact]
    public void DisplayDipRect_ClampsWindowScaleBelowOne()
    {
        var d = new DisplayInfo("P", 0, 0, 1000, 500, 1.0, true);
        var r = ScreenPenMath.DisplayDipRect(d, 0, 0, windowScale: 0);
        Assert.Equal(1000, r.Width, 3);
    }

    [Fact]
    public void ScreenPenMath_EvaluatesAnimatedStrokeAndNibPose()
    {
        var box = ScreenPenMath.BuildWobblyRect(100, 100, 200, 120);
        Assert.True(box.Count > 20);

        var (midPts, midNib) = ScreenPenMath.EvaluateStroke(box, 0.5);
        Assert.True(midPts.Count > 2 && midPts.Count < box.Count);
        Assert.True(midNib.IsDown);

        var (endPts, endNib) = ScreenPenMath.EvaluateStroke(box, 1.0);
        Assert.Equal(box.Count, endPts.Count);
        Assert.False(endNib.IsDown);

        var wav = DrawingFoleySynthesizer.SynthesizePaperScratchWav(160);
        Assert.True(wav.Length > 44);
        Assert.Equal((byte)'R', wav[0]);
        Assert.Equal((byte)'I', wav[1]);
    }

    [Fact]
    public void ScrollFollowController_TranslatesAndFadesOffscreenMarks()
    {
        var display = new DisplayInfo("PRIMARY", 0, 0, 1920, 1080, 1.0, true);
        var ctrl = new ScrollFollowController();
        ctrl.SetMarks([new DrawElement { Kind = DrawElementKind.Circle, X = 500, Y = 50 }]);

        // Scroll upward enough to push mark well past top edge repeatedly until faded out
        for (var i = 0; i < 6; i++)
            ctrl.ApplyScrollDelta(new ScreenScrollDelta(nint.Zero, 0, -120, DateTimeOffset.UtcNow), display);

        Assert.Empty(ctrl.Snapshot());
    }

    [Fact]
    public void Drawing3D_BuildsGeometryParsesDynamicJsonSceneAndResolvesLabelCollisions()
    {
        var curve = CatmullRomCurve.Sample([new(0, 0, 0), new(1, 2, 0), new(3, 1, 0)], 6);
        Assert.True(curve.Count > 10);

        var tris = EarClipping.Triangulate([new(0, 0), new(2, 0), new(2, 2), new(0, 2)]);
        Assert.Equal(6, tris.Count);

        var jsonScene = """
        {
          "id": "custom_piston",
          "title": "Custom Hydraulic Piston",
          "subtitle": "AI-generated 3D explainer",
          "parts": [
            { "id": "barrel", "label": "Cylinder Barrel", "primitive": "cylinder", "position": [0, 0, 0], "scale": [1, 1.4, 1], "color": "#93C5FD" },
            { "id": "rod", "label": "Piston Rod", "primitive": "cylinder", "position": [0, 0.05, 0], "scale": [0.4, 1.8, 0.4], "color": "#FDBA74" }
          ]
        }
        """;
        var scene = DynamicSceneLoader.ParseFromJson(jsonScene);
        Assert.Equal("Custom Hydraulic Piston", scene.Title);
        Assert.Equal(2, scene.Nodes.Count);

        using var renderer = new DaVinciStudioRenderer();
        renderer.LoadScene(scene);
        var labels = renderer.GetProjectedLabels(800, 500);
        Assert.Equal(2, labels.Count);
        Assert.True(Math.Abs(labels[0].LabelY - labels[1].LabelY) >= 27.5f);
    }
}
