// Speichert über einen Link, denn aus .NET kommt der Browser nicht an die Downloads.
export function save(bytes, type, name) {
    const link = document.createElement('a');
    link.href = URL.createObjectURL(new Blob([bytes], { type }));
    link.download = name;
    link.click();
    // Safari liest die Adresse erst kurz nach dem Klick.
    setTimeout(() => URL.revokeObjectURL(link.href), 60_000);
}
