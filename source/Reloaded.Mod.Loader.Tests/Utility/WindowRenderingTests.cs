using System.Windows;
using System.Windows.Media;
using Reloaded.Mod.Launcher.Utility;

namespace Reloaded.Mod.Loader.Tests.Utility;

public class WindowRenderingTests
{
    [Theory]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void ExplicitPreferenceOverridesPlatformDefault(bool? configured, bool wine, bool expected) =>
        Assert.Equal(expected, WindowRendering.UseOpaque(configured, wine));

    [Fact]
    public async Task OpaqueStylePreservesChromeAndRestoresTheCurrentTheme()
    {
        var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var original = new Style(typeof(Window));
                original.Setters.Add(new Setter(Window.AllowsTransparencyProperty, true));
                original.Setters.Add(new Setter(Window.WindowStyleProperty, WindowStyle.None));
                original.Setters.Add(new Setter(Window.MinWidthProperty, 700.0));
                var theme = new ResourceDictionary { ["ReloadedWindow"] = original,
                    ["BackgroundColorBrush"] = new SolidColorBrush(Color.FromArgb(20, 30, 40, 50)) };
                var resources = new ResourceDictionary(); resources.MergedDictionaries.Add(theme);
                var rendering = new WindowRendering(); rendering.Apply(resources, true);
                var style = (Style)resources["ReloadedWindow"];
                Assert.Same(original, style.BasedOn);
                var window = new Window { Style = style };
                Assert.False(window.AllowsTransparency); Assert.Equal(WindowStyle.None, window.WindowStyle);
                Assert.Equal(700, window.MinWidth);
                Assert.Equal(255, ((SolidColorBrush)window.Background).Color.A);
                window.Close();
                var replacement = new Style(typeof(Window)); theme["ReloadedWindow"] = replacement;
                rendering.Apply(resources, true);
                Assert.Same(replacement, ((Style)resources["ReloadedWindow"]).BasedOn);
                rendering.Apply(resources, false);
                Assert.Same(replacement, resources["ReloadedWindow"]);
                result.SetResult();
            }
            catch (Exception e) { result.SetException(e); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await result.Task.WaitAsync(TimeSpan.FromSeconds(10));
        thread.Join();
    }
}
