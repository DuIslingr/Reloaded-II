using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Reloaded.Mod.Launcher.Utility;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class AsyncPreviewTests
{
    [Fact]
    public async Task CancelledCarouselDoesNotStartCacheOrNetworkWork()
    {
        using var ui = new Owner(); using var cancel = new CancellationTokenSource(); cancel.Cancel();
        var carousel = await ui.Call(() => new HandyControl.Controls.Carousel());
        await carousel.AddImageFromUri(new Uri("https://example.invalid/never-requested.png"), null, cancel.Token);
        Assert.Equal(0, await ui.Call(() => carousel.Items.Count));
    }

    [Fact]
    public async Task SidebarImageSourceTargetReceivesTheAsynchronousPreview()
    {
        using var ui = new Owner(); var expected = Pixel(60);
        var button = await ui.Call(() =>
        {
            var target = new Reloaded.WPF.Controls.CircleButton();
            AsyncPreview.SetFallback(target, Pixel(0)); AsyncPreview.SetRequest(target, new PreviewImageRequest(() => expected)); return target;
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!await ui.Call(() => ReferenceEquals(button.ImageSource, expected))) await Task.Delay(10, timeout.Token);
    }

    [Fact]
    public async Task SlowDecodeDoesNotBlockDispatcherAndPublishesFrozenResultOnOwner()
    {
        using var ui = new Owner(); using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expected = Pixel(80); var image = await ui.Call(() => ImageWithFallback());
        await ui.Call(() => AsyncPreview.SetRequest(image, new PreviewImageRequest(() => { started.SetResult(); release.Wait(); return expected; })));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(42, await ui.Call(() => 42).WaitAsync(TimeSpan.FromSeconds(2)));
        }
        finally { release.Set(); }
        await Published(ui, image, expected);
        Assert.True(expected.IsFrozen);
    }

    [Fact]
    public async Task SupersededResultCannotReplaceTheNewSelection()
    {
        using var ui = new Owner(); using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var old = Pixel(10); var current = Pixel(20); var image = await ui.Call(() => ImageWithFallback());
        var oldRequest = new PreviewImageRequest(() => { started.SetResult(); release.Wait(); return old; });
        var oldSettled = Settled(oldRequest);
        await ui.Call(() => AsyncPreview.SetRequest(image, oldRequest));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await ui.Call(() => AsyncPreview.SetRequest(image, new PreviewImageRequest(() => current)));
            await Published(ui, image, current);
        }
        finally { release.Set(); }
        await oldSettled.WaitAsync(SettleTimeout);
        Assert.Same(current, await ui.Call(() => image.Source));
    }

    [Fact]
    public async Task UnloadDiscardsLateWorkAndReloadRestartsCurrentRequest()
    {
        using var ui = new Owner(); using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var expected = Pixel(30); var image = await ui.Call(() => ImageWithFallback());
        var request = new PreviewImageRequest(() => { started.TrySetResult(); release.Wait(); return expected; });
        var lateSettled = Settled(request);
        await ui.Call(() => AsyncPreview.SetRequest(image, request));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await ui.Call(() => image.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)));
        release.Set(); await lateSettled.WaitAsync(SettleTimeout);
        Assert.NotSame(expected, await ui.Call(() => image.Source));
        await ui.Call(() => image.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)));
        await Published(ui, image, expected);
    }

    [Fact]
    public async Task FailedDecodeRetainsFallbackAndAllowsNextRequest()
    {
        using var ui = new Owner(); var image = await ui.Call(() => ImageWithFallback());
        var failing = new PreviewImageRequest(() => throw new InvalidDataException("Owned bad preview"));
        var failed = Settled(failing);
        await ui.Call(() => AsyncPreview.SetRequest(image, failing));
        await failed.WaitAsync(SettleTimeout);
        Assert.Same(await ui.Call(() => AsyncPreview.GetFallback(image)), await ui.Call(() => image.Source));
        var expected = Pixel(40); await ui.Call(() => AsyncPreview.SetRequest(image, new PreviewImageRequest(() => expected)));
        await Published(ui, image, expected);
    }

    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Completes after the next load of <paramref name="request"/> has been published, discarded or failed.</summary>
    private static Task Settled(PreviewImageRequest request)
    {
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<PreviewImageRequest> handler = null;
        handler = settledRequest =>
        {
            if (!ReferenceEquals(settledRequest, request)) return;
            AsyncPreview.Settled -= handler;
            settled.TrySetResult();
        };
        AsyncPreview.Settled += handler;
        return settled.Task;
    }

    private static Image ImageWithFallback()
    {
        var image = new Image(); var fallback = Pixel(0); image.Source = fallback; AsyncPreview.SetFallback(image, fallback); return image;
    }
    private static BitmapSource Pixel(byte value)
    {
        var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { value, 0, 0, 255 }, 4); image.Freeze(); return image;
    }
    private static async Task Published(Owner ui, Image image, ImageSource expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!await ui.Call(() => ReferenceEquals(image.Source, expected))) await Task.Delay(10, timeout.Token);
    }
    private sealed class Owner : IDisposable
    {
        private readonly Thread _thread;
        private readonly TaskCompletionSource<Dispatcher> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Dispatcher OwnerDispatcher => _ready.Task.GetAwaiter().GetResult();
        public Owner()
        {
            _thread = new Thread(() => { var dispatcher = Dispatcher.CurrentDispatcher; SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher)); _ready.SetResult(dispatcher); Dispatcher.Run(); }) { IsBackground = true };
            _thread.SetApartmentState(ApartmentState.STA); _thread.Start();
        }
        public Task Call(Action action) => OwnerDispatcher.InvokeAsync(action).Task;
        public Task<T> Call<T>(Func<T> action) => OwnerDispatcher.InvokeAsync(action).Task;
        public void Dispose() { OwnerDispatcher.Invoke(() => Dispatcher.CurrentDispatcher.InvokeShutdown()); _thread.Join(TimeSpan.FromSeconds(3)); }
    }
}
