using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;
using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform.Windows;

/// <summary>Start beim Anmelden über den Run-Schlüssel des Benutzers.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAutostart(string program) : IAutostart
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "toolbox-desktop";

    // In Anführungszeichen, sonst endet der Pfad am ersten Leerzeichen.
    private readonly string _command = $"\"{program}\"";

    public bool Supported => true;

    public bool Enabled
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(Run);
                return key?.GetValue(Name) as string == _command;
            }
            catch (Exception ex) when (ex is IOException or SecurityException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        set
        {
            try
            {
                using var key = Registry.CurrentUser.CreateSubKey(Run);
                if (value)
                    key.SetValue(Name, _command);
                else
                    key.DeleteValue(Name, throwOnMissingValue: false);
            }
            catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException)
            {
                throw new IOException(ex.Message, ex);
            }
        }
    }
}
