namespace Toolbox.Desktop.Services;

public static class SecretStoreCheck
{
    /// <summary>
    /// Lesen zeigt, ob ein vorhandener Eintrag freigegeben ist, aber nicht, ob Schreiben geht. Das zeigt ein
    /// zweiter Eintrag: am Mac verdürbe schon ein Schreibversuch den vorhandenen, wenn ein anderer Bau der App
    /// ihn angelegt hat.
    /// </summary>
    /// <param name="probe">Zu einem Namen der Speicher für den Eintrag, der so heißt.</param>
    public static void Run(string name, Func<string, ISecretStore> probe)
    {
        const string value = "Probe";
        probe(name).Read();
        // Jedes Mal ein neuer Name: einen liegen gebliebenen gäbe der Schlüsselbund einem neuen Bau nicht frei.
        var store = probe($"{name}-probe-{Guid.NewGuid():N}");
        try
        {
            store.Write(value);
            if (store.Read() != value)
                throw new SecretStoreException("Die Anmeldung lässt sich auf diesem Rechner nicht aufbewahren.");
        }
        finally
        {
            store.Delete();
        }
    }
}
