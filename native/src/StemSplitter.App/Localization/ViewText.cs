using System.Globalization;
using StemSplitter.Core.Localization;

namespace StemSplitter.App.Localization;

/// <summary>
/// The words written in the views themselves (labels, headings, buttons, accessibility names), from
/// <c>Localization/ViewStrings.resx</c>. Words a view model computes come from its own catalog
/// (<see cref="ViewModels.Localization.UiText"/>). The language is the one chosen at launch.
/// </summary>
public static class ViewText
{
    /// <summary>The views' catalog.</summary>
    public static TextCatalog Catalog { get; } = new("StemSplitter.App.Localization.ViewStrings", typeof(ViewText).Assembly);

    /// <summary>The text of <paramref name="key"/> in the display language.</summary>
    public static string Get(string key) => Catalog.Get(key, CultureInfo.CurrentUICulture);

    /// <summary><see cref="Get"/> with its placeholders filled.</summary>
    public static string Format(string key, params object?[] args) =>
        TextCatalog.SafeFormat(CultureInfo.CurrentCulture, Catalog.Get(key, CultureInfo.CurrentUICulture), args);
}
