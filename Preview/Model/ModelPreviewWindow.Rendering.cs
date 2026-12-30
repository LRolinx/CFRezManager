using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace CFRezManager;

public partial class ModelPreviewWindow
{
    private ModelVisual3D _scene = null!;
    private LithTechModelSceneBuilder.Bounds _bounds;
    private readonly List<Action> _fallbackMeshes = [];
    private LithTechNativePose? _pose;
    private ModelGpuRenderer? _gpu;
    private bool _frameQueued, _geometryChanged, _materialsChanged, _useWpf;

    private void RequestFrame(bool materialsChanged = false)
    {
        _materialsChanged |= materialsChanged;
        if (_frameQueued || !IsLoaded || _closed || _useWpf) return;
        _frameQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, DrawFrame);
    }

    private void DrawFrame()
    {
        _frameQueued = false;
        if (_closed || !IsVisible || !InputSurface.IsVisible) return;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(InputSurface);
            var origin = InputSurface.TranslatePoint(new System.Windows.Point(), this);
            int width = (int)Math.Round(InputSurface.ActualWidth * dpi.DpiScaleX);
            int height = (int)Math.Round(InputSurface.ActualHeight * dpi.DpiScaleY);
            if (width <= 0 || height <= 0) return;

            if (_gpu == null)
            {
                _gpu = ModelGpuRenderer.Create(new WindowInteropHelper(this).Handle);
                ResetViewButton.ToolTip = $"Direct3D 11 · {_gpu.AdapterName}";
            }
            if (_geometryChanged)
            {
                _gpu.SetModel(_document, (Model3DGroup)_scene.Content, _bounds);
                _geometryChanged = false;
                _materialsChanged = true;
            }
            if (_materialsChanged)
            {
                _gpu.SetMaterials();
                _materialsChanged = false;
            }
            _gpu.Draw(new Int32Rect((int)Math.Round(origin.X * dpi.DpiScaleX),
                (int)Math.Round(origin.Y * dpi.DpiScaleY), width, height), _camera, _scene.Transform.Value, _pose);
            // The composition surface owns presentation. Keep the WPF scene off
            // the visual tree so it cannot submit another copy of the same scene.
            if (ModelViewport.Children.Count > 0) ModelViewport.Children.Clear();
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine(error);
            ResetViewButton.ToolTip = "WPF";
            _useWpf = true;
            _gpu?.Dispose();
            _gpu = null;
            foreach (var build in _fallbackMeshes) build();
            _fallbackMeshes.Clear();
            foreach (var update in _updates) update(_pose);
            if (ModelViewport.Children.Count == 0) ModelViewport.Children.Add(_scene);
        }
    }
}
