using Windows.UI;

namespace NexusExplorer.Helpers;

public static class ColorMath
{
    /// <summary>Linear blend: amount 0 returns <paramref name="a"/>, 1 returns <paramref name="b"/>.</summary>
    public static Color Mix(Color a, Color b, double amount)
    {
        amount = Math.Clamp(amount, 0, 1);
        static byte Lerp(byte x, byte y, double t) => (byte)Math.Round(x + ((y - x) * t));
        return Color.FromArgb(a.A, Lerp(a.R, b.R, amount), Lerp(a.G, b.G, amount), Lerp(a.B, b.B, amount));
    }

    public static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);
}
