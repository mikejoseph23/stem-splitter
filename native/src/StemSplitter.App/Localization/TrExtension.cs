using Avalonia.Markup.Xaml;

namespace StemSplitter.App.Localization;

/// <summary>
/// Text from the views' catalog in XAML: <c>Text="{l:Tr Settings.Heading}"</c> (with
/// <c>xmlns:l="using:StemSplitter.App.Localization"</c>). Read once when the view is built; the display language is
/// chosen at launch, before the window exists.
/// </summary>
public sealed class TrExtension : MarkupExtension
{
    public TrExtension() { }

    public TrExtension(string key) => Key = key;

    /// <summary>The catalog key in <c>ViewStrings.resx</c>.</summary>
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) => ViewText.Get(Key);
}
