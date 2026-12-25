namespace Toolbox.Bilder;

internal enum Fit
{
    /// <summary>Das ganze Bild, höchstens so groß wie angegeben.</summary>
    Inside,

    /// <summary>Genau das angegebene Seitenverhältnis, was übersteht, fällt an beiden Seiten gleich weg.</summary>
    Cover,
}

/// <summary>Die gewünschte Größe. Gilt für das aufrecht gedrehte Bild und vergrößert nie.</summary>
/// <param name="Width">null, wenn nur die Höhe zählt. Bei <see cref="Fit.Cover"/> braucht es beide.</param>
internal sealed record ImageSize(int? Width, int? Height, Fit Fit)
{
    public const int MaxSide = 50_000;

    /// <summary>So groß wird ein Bild mit diesen Maßen.</summary>
    public (int Width, int Height) For(int width, int height)
    {
        var (fromWidth, fromHeight) = CutFor(width, height);
        // Der Ausschnitt ist auf ganze Pixel gerundet; ein gemeinsamer Maßstab verfehlte die Angaben um einzelne Pixel.
        if (Fit == Fit.Cover)
            return (Math.Min(Width ?? fromWidth, fromWidth), Math.Min(Height ?? fromHeight, fromHeight));
        var byWidth = (Width ?? fromWidth) / (double)fromWidth;
        var byHeight = (Height ?? fromHeight) / (double)fromHeight;
        var scale = Math.Min(1, Math.Min(byWidth, byHeight));
        return (Side(fromWidth * scale), Side(fromHeight * scale));
    }

    /// <summary>So viel aus der Mitte bleibt vor dem Verkleinern übrig, beim Einpassen alles.</summary>
    public (int Width, int Height) CutFor(int width, int height)
    {
        if (Fit == Fit.Inside || Width is not { } toWidth || Height is not { } toHeight)
            return (width, height);
        var scale = Math.Min(width / (double)toWidth, height / (double)toHeight);
        return (Math.Min(width, Side(toWidth * scale)), Math.Min(height, Side(toHeight * scale)));
    }

    // Von einem sehr schmalen Bild bliebe sonst nichts übrig.
    private static int Side(double length) => Math.Max(1, (int)Math.Round(length, MidpointRounding.AwayFromZero));
}
