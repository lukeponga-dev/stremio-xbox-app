namespace StremioXboxPrototype.Services;

/// <summary>Chooses how many pixels wide to decode a poster for a card.</summary>
public static class PosterDecode
{
    public const int Minimum = 160;
    public const int Maximum = 540;
    // Focused cards zoom to 110%; decode for that so focus never looks soft.
    private const double FocusZoom = 1.10;
    // Round up to steps so nearby widths share decode sizes and the image cache.
    private const int Step = 40;

    public static int Width(double frameWidth, double rawPixelsPerViewPixel)
    {
        if (double.IsNaN(frameWidth) || frameWidth <= 0) return Maximum;
        if (double.IsNaN(rawPixelsPerViewPixel) || rawPixelsPerViewPixel <= 0) rawPixelsPerViewPixel = 1;
        var pixels = frameWidth * rawPixelsPerViewPixel * FocusZoom;
        var stepped = (int)Math.Ceiling(pixels / Step) * Step;
        return Math.Clamp(stepped, Minimum, Maximum);
    }
}
