using Microsoft.UI.Xaml.Controls;

namespace Auther.App.Windows.Settings;

/// <summary>Describes one lazily-loaded Settings section: nav metadata + control factory.</summary>
public sealed record SettingsSectionDescriptor(
    string Key,
    string Title,
    string Subtitle,
    string Glyph,
    string TileBg,
    string TileFg,
    Func<App, UserControl> Create);
