using System.Windows.Media;
using Window = System.Windows.Window;
using Color = System.Windows.Media.Color;

namespace Reloaded.Mod.Launcher.Utility;

/// <summary>Applies the optional opaque window style before native windows are created.</summary>
internal sealed class WindowRendering
{
    private Style? _installed;

    internal static bool UseOpaque(bool? configured, bool wine) => configured ?? wine;

    internal void Apply(ResourceDictionary resources, bool opaque)
    {
        const string key = "ReloadedWindow";
        if (_installed != null && ReferenceEquals(resources[key], _installed))
            resources.Remove(key);
        _installed = null;
        if (!opaque || resources[key] is not Style original)
            return;

        // Keep the theme's chrome, controls and resize bindings. Only the HWND composition
        // changes; third-party configurator windows are outside this resource dictionary.
        var style = new Style(original.TargetType, original);
        style.Setters.Add(new Setter(Window.AllowsTransparencyProperty, false));
        if (resources["BackgroundColorBrush"] is SolidColorBrush brush)
        {
            var color = brush.Color;
            style.Setters.Add(new Setter(Window.BackgroundProperty,
                new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B))));
        }
        resources[key] = _installed = style;
    }
}
