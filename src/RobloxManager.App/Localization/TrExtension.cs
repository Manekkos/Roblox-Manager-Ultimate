using System.Windows.Markup;
using RobloxManager.Core.Localization;

namespace RobloxManager.App.Localization;

/// <summary>
/// XAML text in the current language: <c>Text="{l:Tr 'Guardar cambios'}"</c>. The language is fixed when the app starts
/// (changing it restarts the app), so the translated string is returned directly.
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string text) => Text = text;

    [ConstructorArgument("text")]
    public string Text { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider) => L.T(Text);
}
