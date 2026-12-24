using Toolbox.Desktop.Services;

namespace Toolbox.Desktop.Platform;

/// <summary>Start beim Anmelden über eine Datei, die das System dabei liest (Mac und Linux).</summary>
/// <param name="content">Steht etwas anderes darin, startet sie nicht diese App, etwa nach dem Verschieben.</param>
public sealed class FileAutostart(string path, string content) : IAutostart
{
    public bool Supported => true;

    public bool Enabled
    {
        get
        {
            try
            {
                return File.Exists(path) && File.ReadAllText(path) == content;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
        set
        {
            try
            {
                if (value && !Enabled)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, content);
                }
                else if (!value && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException(ex.Message, ex);
            }
        }
    }
}
