using System.Runtime.CompilerServices;
using Avalonia.Markup.Xaml;

namespace Toolbox.Desktop;

/// <summary><c>{l:T 'Save'}</c> in XAML, so wie <c>T($"Save")</c> im Code. Die Übersetzung steht in de.json.</summary>
public sealed class TExtension(string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => T(FormattableStringFactory.Create(english));
}
