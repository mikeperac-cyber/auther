using System.Numerics;
using Auther.App.Shell;
using Auther.Drawing3D;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI;

namespace Auther.App.Windows;

public sealed partial class Studio3DWindow : Window
{
    private readonly App _app;
    private bool _dragging;
    private bool _syncingOrbitSlider;
    private Point _lastPointer;
    // Orbit drags repaint on every pointer move: triangles are pooled and updated in place, while the
    // few callouts (leader lines, pins, badges) are rebuilt per frame.
    private readonly List<Polygon> _triPolygons = new();
    private readonly List<UIElement> _callouts = new();
    private Ellipse? _shadow;
    private static readonly Dictionary<Color, SolidColorBrush> BrushCache = new();
    private static readonly SolidColorBrush InkStroke = new(Color.FromArgb(190, 43, 38, 32));
    private static readonly SolidColorBrush SelectedStroke = new(Color.FromArgb(255, 45, 91, 227));

    private static SolidColorBrush Brush(Color color)
    {
        if (!BrushCache.TryGetValue(color, out var brush))
        {
            brush = new SolidColorBrush(color);
            BrushCache[color] = brush;
        }
        return brush;
    }

    public Studio3DWindow(App app)
    {
        _app = app;
        InitializeComponent();
        TransparentBackdrop.MakeBorderlessCardWindow(this, TitleBarRegion, darkBorder: true);
        var scale = _app.Capture.GetPrimaryDisplay().ScaleFactor;
        AppWindow.Resize(new SizeInt32(TransparentBackdrop.DipToPx(920, scale), TransparentBackdrop.DipToPx(620, scale)));
        RefreshScene();
    }

    public void RefreshScene()
    {
        var scene = _app.Studio3D.ActiveScene;
        SceneTitle.Text = scene.Title;
        SceneSubtitle.Text = scene.Subtitle;
        PartsList.ItemsSource = scene.Nodes.Select(n => n.Label).ToList();
        RenderDaVinciViewport();
    }

    private void RenderDaVinciViewport()
    {
        if (ViewportCanvas is null || _app is null) return;
        var w = (float)Math.Max(260, ViewportCanvas.ActualWidth);
        var h = (float)Math.Max(220, ViewportCanvas.ActualHeight);
        // Callouts from the previous frame go; the floor shadow and the pooled triangles stay in place.
        for (var ci = 0; ci < _callouts.Count; ci++)
        {
            ViewportCanvas.Children.Remove(_callouts[ci]);
        }
        _callouts.Clear();

        // Warm studio floor contact shadow ellipse. Add it only when it is first created: Canvas.Children
        // membership does not show up in FrameworkElement.Parent in WinUI, so re-checking Parent and adding
        // the same ellipse again throws COMException (0x800F1000) and takes the process down.
        var shadowCreated = _shadow is null;
        var shadow = _shadow ??= new Ellipse { Fill = Brush(Color.FromArgb(26, 43, 38, 32)) };
        if (shadowCreated) ViewportCanvas.Children.Add(shadow);
        shadow.Width = w * 0.56;
        shadow.Height = h * 0.16;
        Canvas.SetLeft(shadow, w * 0.22);
        Canvas.SetTop(shadow, h * 0.72);

        var scene = _app.Studio3D.ActiveScene;
        var viewProj = _app.Studio3D.ComputeViewProjection(w, h);
        var lightDir = Vector3.Normalize(new Vector3(0.55f, 0.85f, 0.45f));
        var explode = _app.Studio3D.ExplodeAmount;

        // Collect all projected triangles with depth for painter's sort
        var tris = new List<(float Depth, Point A, Point B, Point C, Color Fill, bool Selected)>();
        foreach (var node in scene.Nodes)
        {
            var isSelected = node.Id == _app.Studio3D.SelectedNodeId;
            var offset = node.Position + node.ExplodeOffset * explode;
            var verts = node.Mesh.Vertices;
            var indices = node.Mesh.Indices;

            for (var i = 0; i + 2 < indices.Count; i += 3)
            {
                var v0 = verts[(int)indices[i]];
                var v1 = verts[(int)indices[i + 1]];
                var v2 = verts[(int)indices[i + 2]];

                var p0 = Vector4.Transform(new Vector4(v0.Position + offset, 1f), viewProj);
                var p1 = Vector4.Transform(new Vector4(v1.Position + offset, 1f), viewProj);
                var p2 = Vector4.Transform(new Vector4(v2.Position + offset, 1f), viewProj);
                if (p0.W <= 0.1f || p1.W <= 0.1f || p2.W <= 0.1f) continue;

                var s0 = ToScreen(p0, w, h);
                var s1 = ToScreen(p1, w, h);
                var s2 = ToScreen(p2, w, h);

                // Backface cull in 2D screen space
                var cross = (s1.X - s0.X) * (s2.Y - s0.Y) - (s1.Y - s0.Y) * (s2.X - s0.X);
                if (cross >= 0) continue;

                var normal = Vector3.Normalize((v0.Normal + v1.Normal + v2.Normal) / 3f);
                var shade = Math.Clamp((Vector3.Dot(normal, lightDir) + 0.45f) / 1.45f, 0.35f, 1.0f);
                var baseCol = node.Color;
                var r = (byte)Math.Clamp((isSelected ? 0.25f : baseCol.X) * shade * 255f, 0, 255);
                var g = (byte)Math.Clamp((isSelected ? 0.48f : baseCol.Y) * shade * 255f, 0, 255);
                var b = (byte)Math.Clamp((isSelected ? 0.95f : baseCol.Z) * shade * 255f, 0, 255);
                var depth = (p0.Z / p0.W + p1.Z / p1.W + p2.Z / p2.W) / 3f;
                tris.Add((depth, s0, s1, s2, Color.FromArgb(245, r, g, b), isSelected));
            }
        }
        // Orbit drags repaint every pointer move: triangles are reused and re-pointed rather than rebuilt.
        // The canvas holds [shadow, polygon 0..shown-1] here, so pooled polygons keep their order.
        var ordered = tris.OrderByDescending(t => t.Depth).ToList();
        var shown = ViewportCanvas.Children.Count - 1;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (i >= _triPolygons.Count) _triPolygons.Add(new Polygon());
            var poly = _triPolygons[i];
            var tri = ordered[i];
            poly.Fill = Brush(tri.Fill);
            poly.Stroke = tri.Selected ? SelectedStroke : InkStroke;
            poly.StrokeThickness = tri.Selected ? 1.4 : 0.85;
            var pts = poly.Points;
            if (pts is not null && pts.Count == 3) { pts[0] = tri.A; pts[1] = tri.B; pts[2] = tri.C; }
            else poly.Points = new PointCollection { tri.A, tri.B, tri.C };
            if (i >= shown) ViewportCanvas.Children.Add(poly);
        }
        for (var i = ordered.Count; i < shown; i++)
            ViewportCanvas.Children.Remove(_triPolygons[i]);

        // 3D-anchored ink callout pins + leader lines
        var labels = _app.Studio3D.GetProjectedLabels(w, h);
        foreach (var lbl in labels.Where(l => l.IsVisible))
        {
            var isSel = lbl.NodeId == _app.Studio3D.SelectedNodeId;
            var line = new Line
            {
                X1 = lbl.AnchorX,
                Y1 = lbl.AnchorY,
                X2 = lbl.LabelX,
                Y2 = lbl.LabelY + 10,
                Stroke = Brush(isSel ? Color.FromArgb(255, 45, 91, 227) : Color.FromArgb(160, 43, 38, 32)),
                StrokeThickness = isSel ? 1.8 : 1.1
            };
            ViewportCanvas.Children.Add(line);
            _callouts.Add(line);

            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = Brush(isSel ? Color.FromArgb(255, 45, 91, 227) : Color.FromArgb(255, 43, 38, 32))
            };
            Canvas.SetLeft(dot, lbl.AnchorX - 4);
            Canvas.SetTop(dot, lbl.AnchorY - 4);
            ViewportCanvas.Children.Add(dot);
            _callouts.Add(dot);

            var badge = new Border
            {
                Background = Brush(isSel ? Color.FromArgb(255, 235, 241, 253) : Color.FromArgb(245, 251, 247, 236)),
                BorderBrush = Brush(isSel ? Color.FromArgb(255, 45, 91, 227) : Color.FromArgb(200, 54, 48, 41)),
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 3, 8, 3),
                Child = new TextBlock
                {
                    Text = lbl.Text,
                    Foreground = Brush(isSel ? Color.FromArgb(255, 45, 91, 227) : Color.FromArgb(255, 43, 38, 32)),
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                }
            };
            Canvas.SetLeft(badge, Math.Clamp(lbl.LabelX, 8, Math.Max(8, w - 150)));
            Canvas.SetTop(badge, Math.Clamp(lbl.LabelY, 8, Math.Max(8, h - 30)));
            ViewportCanvas.Children.Add(badge);
            _callouts.Add(badge);
        }
    }

    private static Point ToScreen(Vector4 clip, float w, float h)
    {
        var ndcX = clip.X / clip.W;
        var ndcY = clip.Y / clip.W;
        return new Point((ndcX * 0.5f + 0.5f) * w, (1f - (ndcY * 0.5f + 0.5f)) * h);
    }

    private void OnPresetButtonClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string presetId)
        {
            _app.Studio3D.LoadScene(DynamicSceneLoader.LoadPreset(presetId));
            ExplodeSlider.Value = 0;
            PartDetailText.Text = "Select a 3D part or click a callout pin to inspect it.";
            RefreshScene();
        }
    }

    private void OnPartSelected(object sender, SelectionChangedEventArgs e)
    {
        var idx = PartsList.SelectedIndex;
        if (idx >= 0 && idx < _app.Studio3D.ActiveScene.Nodes.Count)
        {
            var node = _app.Studio3D.ActiveScene.Nodes[idx];
            _app.Studio3D.SelectedNodeId = node.Id;
            PartDetailText.Text = $"{node.Label}\n\n{node.Description}";
            RenderDaVinciViewport();
        }
    }

    private void OnCanvasPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _dragging = true;
        _lastPointer = e.GetCurrentPoint(ViewportCanvas).Position;
        ViewportCanvas.CapturePointer(e.Pointer);

        var picked = _app.Studio3D.PickNodeAtScreenPoint(
            (float)_lastPointer.X,
            (float)_lastPointer.Y,
            (float)Math.Max(1, ViewportCanvas.ActualWidth),
            (float)Math.Max(1, ViewportCanvas.ActualHeight));
        if (picked is not null)
        {
            _app.Studio3D.SelectedNodeId = picked.Id;
            PartDetailText.Text = $"{picked.Label}\n\n{picked.Description}";
            RenderDaVinciViewport();
        }
    }

    private void OnCanvasPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging) return;
        var cur = e.GetCurrentPoint(ViewportCanvas).Position;
        var dx = (float)(cur.X - _lastPointer.X);
        var dy = (float)(cur.Y - _lastPointer.Y);
        _lastPointer = cur;
        _app.Studio3D.OrbitYaw += dx * 0.012f;
        _app.Studio3D.OrbitPitch = Math.Clamp(_app.Studio3D.OrbitPitch + dy * 0.01f, -1.2f, 1.2f);
        SyncOrbitSlider();
        RenderDaVinciViewport();
    }

    /// <summary>Keeps the Orbit slider thumb in step with dragging the canvas.</summary>
    private void SyncOrbitSlider()
    {
        if (OrbitSlider is null) return;
        _syncingOrbitSlider = true;
        try
        {
            var value = Math.Clamp(_app.Studio3D.OrbitYaw * 100.0, OrbitSlider.Minimum, OrbitSlider.Maximum);
            if (Math.Abs(OrbitSlider.Value - value) > 0.01) OrbitSlider.Value = value;
        }
        finally { _syncingOrbitSlider = false; }
    }

    private void OnCanvasPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        _dragging = false;
        ViewportCanvas.ReleasePointerCapture(e.Pointer);
    }

    private void OnCanvasWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(ViewportCanvas).Properties.MouseWheelDelta;
        _app.Studio3D.OrbitDistance = Math.Clamp(_app.Studio3D.OrbitDistance - delta * 0.0025f, 2.8f, 10f);
        RenderDaVinciViewport();
    }

    private void OnCanvasSizeChanged(object sender, SizeChangedEventArgs e) => RenderDaVinciViewport();

    private void OnExplodeChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_app is null || ViewportCanvas is null) return;
        _app.Studio3D.ExplodeAmount = (float)(e.NewValue / 100.0);
        RenderDaVinciViewport();
    }

    private void OnOrbitChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_app is null || ViewportCanvas is null) return;
        if (_syncingOrbitSlider) return;
        _app.Studio3D.OrbitYaw = (float)(e.NewValue / 100.0);
        RenderDaVinciViewport();
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
}
