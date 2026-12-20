using Haayaa.Core.Theme;

namespace Haayaa.Core.Tests;

public class ColorPaletteTests
{
    [Theory]
    [InlineData("#336699", 0x33, 0x66, 0x99)]
    [InlineData("336699", 0x33, 0x66, 0x99)]
    [InlineData("#fff", 255, 255, 255)]
    [InlineData("#80336699", 0x33, 0x66, 0x99)] // #AARRGGBB : alpha ignoré
    [InlineData("  #000000 ", 0, 0, 0)]
    public void TryParse_AcceptsCommonFormats(string text, byte r, byte g, byte b)
    {
        Assert.True(Rgb.TryParse(text, out var c));
        Assert.Equal(new Rgb(r, g, b), c);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#12")]
    [InlineData("#gggggg")]
    [InlineData("rouge")]
    public void TryParse_RejectsInvalid(string? text)
    {
        Assert.False(Rgb.TryParse(text, out _));
    }

    [Fact]
    public void ToHex_IsLowercaseSixDigits()
    {
        Assert.Equal("#0a1b2c", new Rgb(10, 27, 44).ToHex());
    }

    [Fact]
    public void Contrast_MatchesWcag()
    {
        Assert.Equal(21, ColorPalette.White.ContrastWith(ColorPalette.Black), 3);
        Assert.Equal(1, ColorPalette.White.ContrastWith(ColorPalette.White), 3);
        Assert.Equal(4.48, new Rgb(0x77, 0x77, 0x77).ContrastWith(ColorPalette.White), 1);
    }

    [Theory]
    [InlineData(255, 0, 0)]
    [InlineData(12, 140, 233)]
    [InlineData(128, 128, 128)]
    [InlineData(250, 245, 20)]
    public void Hsl_RoundTrips(byte r, byte g, byte b)
    {
        var c = new Rgb(r, g, b);
        var (h, s, l) = c.ToHsl();
        var back = Rgb.FromHsl(h, s, l);
        Assert.InRange(Math.Abs(back.R - r), 0, 1);
        Assert.InRange(Math.Abs(back.G - g), 0, 1);
        Assert.InRange(Math.Abs(back.B - b), 0, 1);
    }

    private static byte[] Image(int width, int height, Func<int, int, Rgb> pixel)
    {
        var data = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var c = pixel(x, y);
                var i = (y * width + x) * 4;
                (data[i], data[i + 1], data[i + 2], data[i + 3]) = (c.B, c.G, c.R, 255);
            }
        }

        return data;
    }

    [Fact]
    public void Extract_FindsDominantColorsByWeight()
    {
        var red = new Rgb(200, 30, 40);
        var blue = new Rgb(20, 60, 200);
        var img = Image(100, 100, (x, _) => x < 70 ? red : blue);

        var palette = ColorPalette.Extract(img, 100, 100, count: 4);
        Assert.NotEmpty(palette);
        var (first, w1) = palette[0];
        Assert.True(Math.Abs(first.R - red.R) < 12 && Math.Abs(first.B - red.B) < 12, $"première couleur : {first}");
        Assert.InRange(w1, 0.6, 0.8);
        Assert.Contains(palette, p => Math.Abs(p.Color.B - blue.B) < 12 && Math.Abs(p.Color.R - blue.R) < 12);
        Assert.Equal(1.0, palette.Sum(p => p.Weight), 2);
    }

    [Fact]
    public void Extract_InvalidInput_ReturnsEmpty()
    {
        Assert.Empty(ColorPalette.Extract(new byte[10], 100, 100));
        Assert.Empty(ColorPalette.Extract(Array.Empty<byte>(), 0, 0));
    }

    [Fact]
    public void PickAccent_PrefersVividColors_AndIgnoresGrayPalettes()
    {
        var gray = new List<(Rgb, double)> { (new Rgb(30, 30, 30), 0.7), (new Rgb(200, 200, 200), 0.3) };
        Assert.Null(ColorPalette.PickAccent(gray));

        var orange = new Rgb(240, 130, 20);
        var mixed = new List<(Rgb, double)> { (new Rgb(25, 25, 30), 0.8), (orange, 0.2) };
        Assert.Equal(orange, ColorPalette.PickAccent(mixed));
    }

    [Fact]
    public void AdjustAccent_KeepsReadableLightness()
    {
        var darkBlue = new Rgb(10, 20, 90);
        var onDark = ColorPalette.AdjustAccent(darkBlue, darkTheme: true);
        Assert.True(onDark.ToHsl().L >= 0.57);

        var paleYellow = new Rgb(250, 245, 200);
        var onLight = ColorPalette.AdjustAccent(paleYellow, darkTheme: false);
        Assert.True(onLight.ToHsl().L <= 0.53);
    }

    [Fact]
    public void ReadableTextOn_PicksBestContrast()
    {
        Assert.Equal(ColorPalette.White, ColorPalette.ReadableTextOn(new Rgb(20, 20, 60)));
        Assert.NotEqual(ColorPalette.White, ColorPalette.ReadableTextOn(new Rgb(250, 230, 120)));
    }
}
