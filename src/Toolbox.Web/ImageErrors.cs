namespace Toolbox.Web;

/// <summary>Was die Bilder-Seiten sagen, wenn etwas nicht geklappt hat.</summary>
internal static class ImageErrors
{
    public static string SignedOut(string button)
        => T($"Your sign-in has expired. Sign in in a new tab, then click “{button}” here again.");

    public static string TooLarge(long size) => T($"Too large: {ImageQueue.Megabytes(size)}, the limit is 30 MB per picture.");

    /// <summary>Ob ein neuer Versuch helfen kann, etwa nach einer Störung im Netz.</summary>
    // So antworten nginx und Cloudflare, wenn die Toolbox dahinter nicht rechtzeitig antwortet.
    public static bool CanRetry(int status) => status is 0 or 502 or 503 or 504 or (>= 520 and <= 530);

    /// <param name="status">Der HTTP-Status; 0 ohne Antwort.</param>
    /// <param name="detail">Was die Toolbox selbst dazu sagt.</param>
    /// <param name="button">Womit es sich noch einmal versuchen lässt.</param>
    public static string Describe(int status, string? detail, string button)
        => detail ?? (CanRetry(status)
            ? T($"Toolbox cannot be reached right now. “{button}” tries again.")
            : status switch
            {
                401 => SignedOut(button),
                403 => T($"You do not have permission for this."),
                404 => T($"The module “bilder” is not active."),
                413 => T($"The reverse proxy does not let files this large through (client_max_body_size)."),
                _ => T($"Unexpected answer (status {status})."),
            });
}
