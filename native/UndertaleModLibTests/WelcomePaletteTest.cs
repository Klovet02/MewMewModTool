using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class WelcomePaletteTest
{
    private static readonly byte[] Palette =
    {
        0x90, 0x8A, 0xFF, 255, 0xDB, 0xAE, 0xC0, 255, 0xF5, 0x93, 0xFC, 255, 0xF7, 0xDD, 0x91, 255,
        0xDB, 0xAE, 0xC0, 255, 0x90, 0x8A, 0xFF, 255, 0xDB, 0xAE, 0xC0, 255, 0x98, 0x77, 0xF4, 255
    };

    [Theory]
    [InlineData("Mew4Mew", 0xFF8A90, 0xC0AEDB)]
    [InlineData("Swapped", 0xC0AEDB, 0xFF8A90)]
    [InlineData("Magenta", 0xFC93F5, 0xC0AEDB)]
    [InlineData("Teal and Ruby", 0x91DDF7, 0xF47798)]
    public void maps_only_the_original_colors(string name, int pink, int maddie)
    {
        byte[] pixels =
        {
            0x90, 0x8A, 0xFF, 255, 0xDB, 0xAE, 0xC0, 128,
            7, 8, 9, 255, 0x90, 0x8A, 0xFF, 0
        };
        welcome_palette.apply(pixels, Palette, name);
        Assert.Equal(pink, pixels[0] | pixels[1] << 8 | pixels[2] << 16);
        Assert.Equal(maddie, pixels[4] | pixels[5] << 8 | pixels[6] << 16);
        Assert.Equal((byte)255, pixels[3]);
        Assert.Equal((byte)128, pixels[7]);
        Assert.Equal(new byte[] { 7, 8, 9, 255, 0x90, 0x8A, 0xFF, 0 }, pixels[8..]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown")]
    public void old_or_unknown_palettes_use_mew4mew(string? name)
    {
        Assert.Equal("Mew4Mew", welcome_palette.clean(name));
    }

    [Fact]
    public void custom_palette_maps_original_colors_without_chaining()
    {
        byte[] pixels =
        {
            0x90, 0x8A, 0xFF, 255, 0xDB, 0xAE, 0xC0, 128,
            7, 8, 9, 255, 0x90, 0x8A, 0xFF, 0
        };
        var colors = new Dictionary<string, string>
        {
            ["#FF8A90"] = "#C0AEDB",
            ["#C0AEDB"] = "#123456"
        };
        welcome_palette.apply(pixels, Palette, "Custom", colors);
        Assert.Equal(new byte[]
        {
            0xDB, 0xAE, 0xC0, 255, 0x56, 0x34, 0x12, 128,
            7, 8, 9, 255, 0x90, 0x8A, 0xFF, 0
        }, pixels);
    }

    [Fact]
    public void custom_colors_normalize_and_copy_only_valid_slots()
    {
        var values = new Dictionary<string, string>
        {
            ["#ff8a90"] = "c0aedb",
            ["#C0AEDB"] = "#invalid",
            ["#DEAD00"] = "#123456",
            ["#FFFFFF"] = "#00000000"
        };
        var saved = welcome_palette.custom_colors(values);
        Assert.Single(saved);
        Assert.Equal("#C0AEDB", saved["#FF8A90"]);
        values["#ff8a90"] = "#000000";
        Assert.Equal("#C0AEDB", saved["#FF8A90"]);
        Assert.Empty(welcome_palette.custom_colors(null));
    }

    [Theory]
    [InlineData("Mew4Mew", "#FF8A90", "#C0AEDB")]
    [InlineData("Swapped", "#C0AEDB", "#FF8A90")]
    [InlineData("Magenta", "#FC93F5", "#C0AEDB")]
    [InlineData("Teal and Ruby", "#91DDF7", "#F47798")]
    public void custom_palette_can_start_from_any_preset(string name, string pink, string maddie)
    {
        var colors = welcome_palette.from_preset(Palette, name);
        Assert.Equal(welcome_palette.Slots.Length, colors.Count);
        Assert.Equal(pink, colors["#FF8A90"]);
        Assert.Equal(maddie, colors["#C0AEDB"]);
        Assert.Equal("#950231", colors["#950231"]);
    }

    [Fact]
    public void custom_selection_survives_a_missing_color_map()
    {
        Assert.Equal("Custom", welcome_palette.clean("Custom"));
        byte[] pixels = { 0x90, 0x8A, 0xFF, 255 };
        welcome_palette.apply(pixels, Array.Empty<byte>(), "Custom", null);
        Assert.Equal(new byte[] { 0x90, 0x8A, 0xFF, 255 }, pixels);
    }
}
