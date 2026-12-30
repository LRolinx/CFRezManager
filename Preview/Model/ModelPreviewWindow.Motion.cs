using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using static CFRezManager.LocalizedText;

namespace CFRezManager;

public partial class ModelPreviewWindow
{
    private LithTechModelDocument _document = null!;
    private readonly List<Action<LithTechNativePose?>> _updates = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1000.0 / 30) };
    private readonly Stopwatch _elapsed = new();
    private IReadOnlyList<LithTechAnimation> _clips = [];
    private LithTechAnimationBinding[] _bindings = [];
    private IReadOnlyList<ExplorerItem>? _files;
    private bool _closed, _changing, _playbackReady;
    internal Func<IReadOnlyList<ExplorerItem>>? MotionFiles { get; set; }

    private void InitializePlayback()
    {
        MotionBar.Visibility = Visibility.Visible;
        LibraryButton.Content = T("ModelLibrary");
        LibraryButton.Visibility = _document.NativeChildModels.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        PreviousClipButton.ToolTip = T("PreviousClip");
        NextClipButton.ToolTip = T("NextClip");
        SetClips(_document, 0);
        if (IsLoaded) PlaybackLoaded(this, new RoutedEventArgs());
        else Loaded += PlaybackLoaded;
    }

    private async void PlaybackLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= PlaybackLoaded;
        int version = _version;
        try
        {
            if (_closed || _document.NativeChildModels.Count == 0 || MotionFiles is not { } find) return;
            MotionBar.IsEnabled = false;
            LibraryButton.Content = T("ModelSearching");
            var files = await Task.Run(find);
            if (_closed || version != _version) return;
            _files = files;
            foreach (var file in _files)
            {
                if (_closed || version != _version) return;
                try
                {
                    await BindLibraryAsync(file);
                    break;
                }
                catch (Exception ex) { Debug.WriteLine(ex); }
            }
        }
        catch (Exception ex) { Debug.WriteLine(ex); }
        finally
        {
            if (!_closed && version == _version)
            {
                LibraryButton.Content = T("ModelLibrary");
                MotionBar.IsEnabled = true;
                _playbackReady = true;
                StartPlayback();
            }
        }
    }

    private void SetClips(LithTechModelDocument source, int child)
    {
        Pause();
        _changing = true;
        _clips = source.NativeAnimations;
        if (child == 0) LibraryButton.ToolTip = null;
        _bindings = child == 0 ? [] : _document.NativeAnimationBindings.Where(b => b.ChildIndex == child).ToArray();
        ClipBox.ItemsSource = _clips.Select(c => c.Name).Prepend(T("ModelRest")).ToArray();
        ClipBox.IsEnabled = _clips.Count > 0;
        int first = 0;
        while (first < _clips.Count && _clips[first].Times[^1] == 0) first++;
        ClipBox.SelectedIndex = first < _clips.Count ? first + 1 : Math.Min(1, _clips.Count);
        _changing = false;
        SelectClip();
    }

    private void StepClip(object sender, RoutedEventArgs e)
    {
        int count = _clips.Count;
        if (count == 0) return;
        int current = ClipBox.SelectedIndex;
        ClipBox.SelectedIndex = sender == NextClipButton
            ? current >= count ? 1 : current + 1
            : current <= 1 ? count : current - 1;
    }

    private void Clip_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_changing && ClipBox.SelectedIndex >= 0) SelectClip();
    }

    private void SelectClip()
    {
        int index = ClipBox.SelectedIndex - 1;
        PreviousClipButton.IsEnabled = NextClipButton.IsEnabled = _clips.Count > 1 || (index < 0 && _clips.Count > 0);
        TimeText.ToolTip = null;
        _changing = true;
        Timeline.Value = 0;
        Timeline.Maximum = index < 0 ? 0 : _clips[index].Times[^1];
        _changing = false;
        PlayButton.IsEnabled = Timeline.IsEnabled = Timeline.Maximum > 0;
        Pause();
        RenderPose();
        FitPose();
        StartPlayback();
    }

    // Animation roots can be far from the bind pose. Fit once on selection,
    // keeping the same transform during playback so root motion is visible.
    private void FitPose()
    {
        var visual = _scene;
        if (_gpu != null)
            foreach (var update in _updates) update(_pose);
        var box = _updates.Count == 0 ? _bounds.NormalizedBox : visual.Content.Bounds;
        if (box.IsEmpty) return;
        double radius = new Vector3D(box.SizeX, box.SizeY, box.SizeZ).Length / 2;
        if (!double.IsFinite(radius) || radius < 1e-8) return;
        double aspect = ModelViewport.ActualHeight > 0 ? ModelViewport.ActualWidth / ModelViewport.ActualHeight : 1.6;
        double scale = 0.87 * InitialDistance * Math.Sin(Math.Atan(Math.Tan(Math.PI / 8) / Math.Max(1, aspect))) / radius;
        var transform = Matrix3D.Identity;
        transform.Translate(new Vector3D(-box.X - box.SizeX / 2, -box.Y - box.SizeY / 2, -box.Z - box.SizeZ / 2));
        transform.Scale(new Vector3D(scale, scale, scale));
        visual.Transform = new MatrixTransform3D(transform);
        RequestFrame();
    }

    private void Play_Click(object sender, RoutedEventArgs e) => TogglePlayback();

    private void TogglePlayback()
    {
        if (_timer.IsEnabled) { Pause(); return; }
        StartPlayback();
    }

    private void StartPlayback()
    {
        if (!_playbackReady || _closed || !PlayButton.IsEnabled || Timeline.Maximum <= 0) return;
        if (Timeline.Value >= Timeline.Maximum) Timeline.Value = 0;
        _elapsed.Restart();
        _timer.Start();
        PlayButton.Content = T("PreviewPause");
    }

    private void Pause()
    {
        _timer.Stop();
        _elapsed.Reset();
        PlayButton.Content = T("PreviewPlay");
    }

    private void Timeline_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_changing && _updates.Count > 0) RenderPose();
    }

    private void RenderPose()
    {
        int index = ClipBox.SelectedIndex - 1;
        double time = Timeline.Value;
        TimeText.Text = $"{time / 1000:0.00} / {Timeline.Maximum / 1000:0.00} s";
        try
        {
            LithTechNativePose? pose = null;
            if (index >= 0)
            {
                var clip = _clips[index];
                var times = clip.Times;
                int from = Array.BinarySearch(times, (uint)time);
                if (from < 0) from = Math.Max(0, ~from - 1);
                while (from + 1 < times.Length && times[from + 1] <= time) from++;
                int to = Math.Min(from + 1, times.Length - 1);
                float fraction = times[to] == times[from] ? 0 :
                    (float)Math.Clamp((time - times[from]) / (times[to] - times[from]), 0, 1);
                var translation = _bindings.Length == 0 ? clip.Translation : _bindings[index].Translation;
                pose = LithTechPoseEvaluator.Evaluate(_document.NativeSkeleton!, clip.Sample(from), clip.Sample(to),
                    fraction, translation);
            }
            _pose = pose;
            if (_gpu == null)
                foreach (var update in _updates) update(pose);
            RequestFrame();
        }
        catch (InvalidDataException ex)
        {
            Pause();
            PlayButton.IsEnabled = false;
            _pose = null;
            foreach (var update in _updates) update(null);
            RequestFrame();
            TimeText.Text = T("ModelAnimationUnavailable");
            TimeText.ToolTip = ex.Message;
        }
    }

    private async void Library_Click(object sender, RoutedEventArgs e)
    {
        Pause();
        ModelNavigation.IsEnabled = false;
        LibraryButton.IsEnabled = false;
        LibraryButton.Content = T("ModelSearching");
        try
        {
            if (_files is null && MotionFiles is { } find) _files = await Task.Run(find);
            if (_closed) return;
            var menu = new ContextMenu { PlacementTarget = LibraryButton };
            if (_document.NativeAnimations.Count > 0)
            {
                var embedded = new MenuItem { Header = T("ModelEmbedded") };
                embedded.Click += (_, _) => SetClips(_document, 0);
                menu.Items.Add(embedded);
            }
            foreach (var file in _files ?? [])
            {
                var entry = new MenuItem { Header = new TextBlock { Text = file.OutputRelativePath } };
                entry.Click += async (_, _) => await LoadLibraryAsync(file);
                menu.Items.Add(entry);
            }
            if (_files is { Count: 0 }) menu.Items.Add(new MenuItem { Header = T("ModelNoLibrary"), IsEnabled = false });
            var local = new MenuItem { Header = T("ModelLocalMotion") };
            local.Click += async (_, _) =>
            {
                var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "LTB|*.ltb" };
                if (dialog.ShowDialog(this) == true)
                    await LoadLibraryAsync(new ExplorerItem { Kind = ExplorerItemKind.LocalFile, Name = dialog.SafeFileName,
                        SourcePath = dialog.FileName, OutputRelativePath = dialog.FileName });
            };
            menu.Items.Add(local);
            LibraryButton.ContextMenu = menu;
            menu.IsOpen = true;
        }
        catch (Exception ex) { ShowLibraryError(ex); }
        finally
        {
            LibraryButton.Content = T("ModelLibrary");
            LibraryButton.IsEnabled = true;
            ModelNavigation.IsEnabled = _models.Count > 1;
        }
    }

    private async Task LoadLibraryAsync(ExplorerItem file)
    {
        MotionBar.IsEnabled = false;
        ModelNavigation.IsEnabled = false;
        try { await BindLibraryAsync(file); }
        catch (Exception ex) { ShowLibraryError(ex); }
        finally
        {
            MotionBar.IsEnabled = true;
            ModelNavigation.IsEnabled = _models.Count > 1;
        }
    }

    private async Task BindLibraryAsync(ExplorerItem file)
    {
        int version = _version;
        var model = await file.LoadModelPreviewAsync();
        if (_closed || version != _version) return;
        int[] matches = _document.NativeChildModels.Select((path, i) => (path, i))
            .Where(p => ("/" + file.OutputRelativePath.Replace('\\', '/')).EndsWith(
                "/" + p.path.Replace('\\', '/').TrimStart('/'), StringComparison.OrdinalIgnoreCase))
            .Select(p => p.i + 1).ToArray();
        if (model is not { NativeAnimations.Count: > 0, NativeSkeleton: not null } || matches.Length != 1 ||
            !LithTechAnimation.MatchesChild(_document, model, matches[0]))
            throw new InvalidDataException(T("ModelIncompatible"));
        SetClips(model, matches[0]);
        LibraryButton.ToolTip = file.OutputRelativePath;
    }

    private void ShowLibraryError(Exception error)
    {
        if (!_closed) System.Windows.MessageBox.Show(this, error.Message, T("ModelLibrary"),
            MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
