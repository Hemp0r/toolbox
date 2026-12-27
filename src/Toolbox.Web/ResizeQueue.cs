using System.Globalization;
using Microsoft.JSInterop;

namespace Toolbox.Web;

/// <summary>Die Bilder der Seite "Größe": eine eigene Liste, die zusätzlich verkleinert.</summary>
public sealed class ResizeQueue : ImageQueue
{
    /// <summary>JPEG, PNG und WebP bleiben, alles andere wird JPEG. Das entscheidet images.js am Inhalt.</summary>
    public const string Keep = "keep";

    private const int MaxSide = 50_000;

    public ResizeQueue(IJSRuntime js) : base(js) => Format = Keep;

    /// <summary>Wie eingetippt, damit auch eine falsche Angabe stehen bleibt.</summary>
    public string Width { get; private set; } = "";

    public string Height { get; private set; } = "";

    /// <summary>"inside" oder "cover".</summary>
    public string Fit { get; private set; } = "inside";

    public override bool Resizes => true;

    public override string? Problem
    {
        get
        {
            var (width, height) = (Width.Trim(), Height.Trim());
            if (Fit == "cover" && (width.Length == 0 || height.Length == 0))
                return T($"Cropping needs a width and a height.");
            if (width.Length == 0 && height.Length == 0)
                return T($"Enter a width or a height.");
            return IsSide(width) && IsSide(height)
                ? null
                : T($"Width and height must be between 1 and 50,000 pixels.");
        }
    }

    protected override string Query
        => base.Query + Side("width", Width.Trim()) + Side("height", Height.Trim()) + $"&fit={Fit}";

    public Task SetWidthAsync(string width)
    {
        Width = width;
        return ForgetResultsAsync();
    }

    public Task SetHeightAsync(string height)
    {
        Height = height;
        return ForgetResultsAsync();
    }

    public Task SetFitAsync(string fit)
    {
        Fit = fit;
        return ForgetResultsAsync();
    }

    // Zu lang für das Zielformat: Das behebt gerade eine andere Größe.
    protected override bool DependsOnSettings(ImageItem item)
        => base.DependsOnSettings(item) || item is { State: ImageState.Failed, Size: <= MaxBytes };

    private static bool IsSide(string text)
        => text.Length == 0
            || int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var side)
                && side is >= 1 and <= MaxSide;

    private static string Side(string name, string text) => text.Length == 0 ? "" : $"&{name}={text}";
}
