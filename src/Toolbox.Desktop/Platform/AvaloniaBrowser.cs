using Avalonia.Controls;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform;

/// <summary>Der Standardbrowser. Auch ihn gibt Avalonia nur über ein Fenster her.</summary>
public sealed class AvaloniaBrowser(TopLevel owner) : IBrowser
{
    public Task<bool> OpenAsync(Uri address) => owner.Launcher.LaunchUriAsync(address);
}
