using System.Windows.Markup;
using CFPublish.Core;

namespace CFPublish;

/// <summary>XAML'de iki dilli metin: {app:T 'Türkçesi', 'English'}.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string turkish, string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Lang.T(turkish, english);
}
