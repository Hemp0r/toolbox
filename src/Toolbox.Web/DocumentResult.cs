namespace Toolbox.Web;

/// <summary>Was DocumentMetadata.razor.js über eine Anfrage weiß; die bereinigte Datei selbst bleibt dort.</summary>
/// <param name="Status">Wie bei <see cref="PdfResult"/>.</param>
/// <param name="Info">Nur nach dem Lesen.</param>
public sealed record DocumentResult(int Status, string? Detail, DocumentInfo? Info)
{
    /// <param name="again">Wie der Nutzer es noch einmal versucht.</param>
    /// <returns>Was der Nutzer lesen soll.</returns>
    public string Explain(string again) => Detail ?? Status switch
    {
        -2 => T($"The answer did not arrive completely. {again}"),
        -3 => T($"The file can no longer be read. Choose it again."),
        // So antworten nginx und Cloudflare, wenn die Toolbox dahinter nicht rechtzeitig antwortet.
        0 or 502 or 503 or 504 or (>= 520 and <= 530) => T($"Toolbox cannot be reached right now. {again}"),
        401 => T($"Your sign-in has expired. Sign in in a new tab. {again}"),
        403 => T($"You do not have permission for this."),
        404 => T($"The module “dokumente” is not active."),
        413 => T($"The reverse proxy does not let files this large through (client_max_body_size)."),
        _ => T($"Unexpected answer (status {Status})."),
    };
}

/// <summary>Die Antwort von <c>POST /api/dokumente/metadata</c>.</summary>
/// <param name="Type">"pdf" oder "docx".</param>
public sealed record DocumentInfo(string Type, DocumentValue[] Values, DocumentRest[] Remaining);

public sealed record DocumentValue(string Name, string Value);

public sealed record DocumentRest(string Kind, int Count);
