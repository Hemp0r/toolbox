namespace Toolbox.Desktop.Services;

public static class SecretStoreCheck
{
    public static string NotKept => T($"The sign-in cannot be kept on this computer.");

    /// <summary>
    /// Probiert es mit einem eigenen Eintrag. Der vorhandene bleibt außen vor: ist er nicht freigegeben, hilft
    /// gerade, sich neu anzumelden.
    /// </summary>
    /// <param name="probe">Zu einem Namen der Speicher für den Eintrag, der so heißt.</param>
    public static void Run(string name, Func<string, ISecretStore> probe)
    {
        const string value = "Probe";
        // Jedes Mal ein neuer Name: einen liegen gebliebenen gäbe der Schlüsselbund einem neuen Bau nicht frei.
        var store = probe($"{name}-probe-{Guid.NewGuid():N}");
        try
        {
            store.Write(value);
            if (store.Read() != value)
                throw new SecretStoreException(NotKept);
        }
        finally
        {
            try
            {
                store.Delete();
            }
            catch (SecretStoreException)
            {
                // Übrig bliebe nur das Wort „Probe“. Warum es vorher nicht ging, ist wichtiger.
            }
        }
    }
}
