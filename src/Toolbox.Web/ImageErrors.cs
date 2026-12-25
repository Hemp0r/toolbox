namespace Toolbox.Web;

/// <summary>Was die Bilder-Seiten sagen, wenn etwas nicht geklappt hat.</summary>
internal static class ImageErrors
{
    public static string SignedOut(string button)
        => $"Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an und klicke dann hier wieder auf „{button}“.";

    public static string TooLarge(long size) => $"Zu groß: {ImageQueue.Megabytes(size)}, erlaubt sind 30 MB je Bild.";

    /// <summary>Ob ein neuer Versuch helfen kann, etwa nach einer Störung im Netz.</summary>
    // So antworten nginx und Cloudflare, wenn die Toolbox dahinter nicht rechtzeitig antwortet.
    public static bool CanRetry(int status) => status is 0 or 502 or 503 or 504 or (>= 520 and <= 530);

    /// <param name="status">Der HTTP-Status; 0 ohne Antwort.</param>
    /// <param name="detail">Was die Toolbox selbst dazu sagt.</param>
    /// <param name="button">Womit es sich noch einmal versuchen lässt.</param>
    public static string Describe(int status, string? detail, string button)
        => detail ?? (CanRetry(status)
            ? $"Die Toolbox ist gerade nicht erreichbar. „{button}“ versucht es noch einmal."
            : status switch
            {
                401 => SignedOut(button),
                403 => "Dafür fehlt die Berechtigung.",
                404 => "Das Modul „bilder“ ist nicht aktiv.",
                413 => "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).",
                _ => $"Unerwartete Antwort (Status {status}).",
            });
}
