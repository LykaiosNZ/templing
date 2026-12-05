using Microsoft.Extensions.Localization;
using MudBlazor;

namespace Templing.Services;

/// <summary>
/// MudBlazor's own text (pagination, a field's clear button, a chip's close…) from <see cref="Strings"/>: its key with
/// "Mud_" in front, e.g. <c>Mud_MudPagination_NextPage</c> (docs/localisation.md lists them). English has none, so
/// MudBlazor uses its built-in English; a translation adds the ones it wants. A key that isn't there is reported as
/// not found, which also sends MudBlazor back to its English.
/// </summary>
public sealed class AppMudLocalizer : MudLocalizer
{
    public override LocalizedString this[string key]
    {
        get
        {
            var text = Strings.ResourceManager.GetString("Mud_" + key, Strings.Culture);
            return new LocalizedString(key, text ?? key, resourceNotFound: text is null);
        }
    }

    public override LocalizedString this[string key, params object[] arguments]
    {
        get
        {
            var s = this[key];
            return s.ResourceNotFound ? s : new LocalizedString(key, string.Format(s.Value, arguments), false);
        }
    }
}
