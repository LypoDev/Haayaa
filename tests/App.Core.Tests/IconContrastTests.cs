using Haayaa.Core.Theme;
using Xunit;

namespace Haayaa.Core.Tests;

public class IconContrastTests
{
    /// <summary>Icône 4×4 : <paramref name="pixel"/> (B, G, R, A) sur chaque pixel, sauf un coin transparent.</summary>
    private static byte[] Icon((byte B, byte G, byte R, byte A) pixel, int transparentCorners = 1)
    {
        var data = new byte[4 * 4 * 4];
        for (var i = 0; i < 16; i++)
        {
            var transparent = i < transparentCorners;
            data[i * 4] = transparent ? (byte)0 : pixel.B;
            data[i * 4 + 1] = transparent ? (byte)0 : pixel.G;
            data[i * 4 + 2] = transparent ? (byte)0 : pixel.R;
            data[i * 4 + 3] = transparent ? (byte)0 : pixel.A;
        }

        return data;
    }

    [Fact]
    public void WhiteIcon_IsDarkened_KeepingAlpha()
    {
        var icon = Icon((250, 250, 250, 255));
        var result = IconContrast.DarkenLightMonochrome(icon, premultiplied: false);

        Assert.NotNull(result);
        Assert.Equal(IconContrast.DarkGray, result![4 * 5]);
        Assert.Equal(IconContrast.DarkGray, result[4 * 5 + 2]);
        Assert.Equal(255, result[4 * 5 + 3]);
        Assert.Equal(0, result[3]); // pixel transparent inchangé
        Assert.Equal(250, icon[4 * 5]); // l'original n'est pas modifié
    }

    [Fact]
    public void PremultipliedWhite_IsDarkenedProportionally()
    {
        // Blanc à demi transparent, prémultiplié : (128, 128, 128, 128).
        var result = IconContrast.DarkenLightMonochrome(Icon((128, 128, 128, 128)), premultiplied: true);

        Assert.NotNull(result);
        Assert.Equal(IconContrast.DarkGray * 128 / 255, result![4 * 5]);
        Assert.Equal(128, result[4 * 5 + 3]);
    }

    [Theory]
    [InlineData(40, 120, 230)] // orange
    [InlineData(200, 150, 60)]  // bleu
    [InlineData(90, 90, 90)]    // gris foncé (déjà lisible)
    [InlineData(150, 220, 250)] // clair mais coloré
    public void ColoredOrDarkIcons_AreLeftAlone(byte b, byte g, byte r)
    {
        Assert.Null(IconContrast.DarkenLightMonochrome(Icon((b, g, r, 255)), premultiplied: false));
    }

    [Fact]
    public void MostlyWhiteWithColoredBadge_DarkensOnlyTheWhite()
    {
        var icon = Icon((255, 255, 255, 255));
        // Pastille rouge sur un pixel (1/15 des pixels visibles).
        icon[4 * 15] = 30;
        icon[4 * 15 + 1] = 30;
        icon[4 * 15 + 2] = 220;
        var result = IconContrast.DarkenLightMonochrome(icon, premultiplied: false);

        Assert.NotNull(result);
        Assert.Equal(IconContrast.DarkGray, result![4 * 5]);
        Assert.Equal(220, result[4 * 15 + 2]); // la pastille garde sa couleur
    }

    [Fact]
    public void TinyOrEmptyIcons_AreLeftAlone()
    {
        Assert.Null(IconContrast.DarkenLightMonochrome(Icon((255, 255, 255, 255), transparentCorners: 12), premultiplied: false));
        Assert.Null(IconContrast.DarkenLightMonochrome(Array.Empty<byte>(), premultiplied: false));
    }
}
