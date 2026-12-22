using System.Windows.Markup;
using Bench.Core.Localization;

namespace Bench.App.Infrastructure;

/// <summary>Localized text in XAML: <c>{i:T nav.overview}</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string key) : MarkupExtension
{
    [ConstructorArgument("key")]
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(Key);
}
