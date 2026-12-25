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
        -2 => $"Die Antwort kam nicht vollständig an. {again}",
        -3 => "Die Datei lässt sich nicht mehr lesen. Wähl sie neu aus.",
        // So antworten nginx und Cloudflare, wenn die Toolbox dahinter nicht rechtzeitig antwortet.
        0 or 502 or 503 or 504 or (>= 520 and <= 530) => $"Die Toolbox ist gerade nicht erreichbar. {again}",
        401 => $"Die Anmeldung ist abgelaufen. Melde dich in einem neuen Tab an. {again}",
        403 => "Dafür fehlt die Berechtigung.",
        404 => "Das Modul „dokumente“ ist nicht aktiv.",
        413 => "Der Reverse Proxy lässt so große Dateien nicht durch (client_max_body_size).",
        _ => $"Unerwartete Antwort (Status {Status}).",
    };
}

/// <summary>Die Antwort von <c>POST /api/dokumente/metadata</c>.</summary>
/// <param name="Type">"pdf" oder "docx".</param>
public sealed record DocumentInfo(string Type, DocumentValue[] Values, DocumentRest[] Remaining);

public sealed record DocumentValue(string Name, string Value);

public sealed record DocumentRest(string Kind, int Count);
