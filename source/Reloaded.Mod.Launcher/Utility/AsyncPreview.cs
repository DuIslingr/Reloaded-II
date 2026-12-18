using System.ComponentModel;
using Image = System.Windows.Controls.Image;

namespace Reloaded.Mod.Launcher.Utility;

/// <summary>A snapshot of the work required to decode an image; evaluated on a worker.</summary>
public sealed class PreviewImageRequest
{
    public Func<ImageSource> Load { get; }
    public PreviewImageRequest(Func<ImageSource> load) => Load = load;
}

/// <summary>Publishes frozen previews on the owner dispatcher and discards superseded/unloaded work.</summary>
public static class AsyncPreview
{
    public static readonly DependencyProperty RequestProperty = DependencyProperty.RegisterAttached("Request", typeof(PreviewImageRequest), typeof(AsyncPreview),
        new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty FallbackProperty = DependencyProperty.RegisterAttached("Fallback", typeof(ImageSource), typeof(AsyncPreview));
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached("State", typeof(State), typeof(AsyncPreview));
    public static void SetRequest(DependencyObject target, PreviewImageRequest? value) => target.SetValue(RequestProperty, value);
    public static PreviewImageRequest? GetRequest(DependencyObject target) => (PreviewImageRequest?)target.GetValue(RequestProperty);
    public static void SetFallback(DependencyObject target, ImageSource value) => target.SetValue(FallbackProperty, value);
    public static ImageSource? GetFallback(DependencyObject target) => (ImageSource?)target.GetValue(FallbackProperty);

    private sealed class State
    {
        public FrameworkElement Target = null!;
        public DependencyProperty Source = null!;
        public CancellationTokenSource? Cancellation;
        public long Generation;
        public bool Active = true;
        public void Cancel() { Generation++; Cancellation?.Cancel(); Cancellation?.Dispose(); Cancellation = null; }
    }

    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement element) return;
        var state = (State?)element.GetValue(StateProperty);
        if (state == null)
        {
            var property = element is Image ? Image.SourceProperty : DependencyPropertyDescriptor.FromName("ImageSource", element.GetType(), element.GetType())?.DependencyProperty;
            if (property == null) return;
            state = new State { Target = element, Source = property }; element.SetValue(StateProperty, state);
            var owner = state;
            element.Unloaded += (_, _) => { owner.Active = false; owner.Cancel(); };
            element.Loaded += (_, _) => { if (!owner.Active) { owner.Active = true; Start(owner); } };
        }
        Start(state);
    }

    private static void Start(State state)
    {
        state.Cancel();
        if (!state.Active) return;
        if (state.Target.GetValue(state.Source) == null) state.Target.SetCurrentValue(state.Source, Fallback(state.Target));
        var request = GetRequest(state.Target);
        if (request == null) { state.Target.SetCurrentValue(state.Source, Fallback(state.Target)); return; }
        state.Cancellation = new CancellationTokenSource();
        _ = LoadAsync(state, request, state.Generation, state.Cancellation.Token);
    }

    private static ImageSource Fallback(FrameworkElement target) => GetFallback(target) ?? Imaging.GetPlaceholderIcon();

    /// <summary>
    /// Raised once a load of <see cref="PreviewImageRequest"/> has been fully handled: its result was published on the
    /// owner dispatcher, or it was discarded (superseded, unloaded, cancelled) or failed. Lets tests wait for completion.
    /// </summary>
    internal static event Action<PreviewImageRequest>? Settled;

    private static async Task LoadAsync(State state, PreviewImageRequest request, long generation, CancellationToken token)
    {
        try { await LoadCoreAsync(state, request, generation, token).ConfigureAwait(false); }
        finally { Settled?.Invoke(request); }
    }

    private static async Task LoadCoreAsync(State state, PreviewImageRequest request, long generation, CancellationToken token)
    {
        ImageSource? result = null;
        try
        {
            result = await Task.Run(() =>
            {
                var image = request.Load();
                if (!image.IsFrozen) image.Freeze();
                return image;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception) { /* A bad/missing preview retains the fallback. */ }
        if (token.IsCancellationRequested || state.Target.Dispatcher.HasShutdownStarted) return;
        try
        {
            await state.Target.Dispatcher.InvokeAsync(() =>
            {
                if (state.Active && generation == state.Generation && !token.IsCancellationRequested)
                    state.Target.SetCurrentValue(state.Source, result ?? Fallback(state.Target));
            });
        }
        catch (OperationCanceledException) { }
    }
}
