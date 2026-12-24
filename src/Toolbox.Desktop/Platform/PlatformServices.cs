using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform;

/// <summary>Was jedes Betriebssystem anders macht.</summary>
/// <param name="KeepsSecrets">false, wenn das Token nur bis zum Beenden der App bleibt.</param>
public sealed record PlatformServices(
    ISecretStore Secrets, bool KeepsSecrets, IHotkeys Hotkeys, IAutostart Autostart)
{
    /// <summary>Die einzige Stelle, die nach Betriebssystem auswählt.</summary>
    public static PlatformServices Create()
        => new(new MemorySecretStore(), KeepsSecrets: false, new UnsupportedHotkeys(), new UnsupportedAutostart());
}
