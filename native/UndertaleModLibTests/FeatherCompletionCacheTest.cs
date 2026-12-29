using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModTool;
using Xunit;
using static UndertaleModTool.FeatherMemberCompletion;

namespace UndertaleModLibTests;

public class FeatherCompletionCacheTest
{
    [Fact]
    public void candidates_preserve_precedence_and_refresh_after_rename()
    {
        using var data = UndertaleData.CreateNew();
        var sprite = new UndertaleSprite { Name = data.Strings.MakeString("sample_asset") };
        data.Sprites.Add(sprite);
        var cache = new FeatherResourceCache();
        var ranking = new FeatherCompletionRanking();
        var local = new[] { new AutocompleteCandidate { Name = "sample_asset", Category = "Local" } };
        Assert.Equal("Local", cache.Completion.matches(cache, data, "sam", false, ranking, local).Single(x => x.Name == "sample_asset").Category);
        Assert.DoesNotContain(cache.Completion.matches(cache, data, "sample_asset", false, ranking), x => x.Name == "sample_asset");
        sprite.Name.Content = "renamed_asset";
        Assert.DoesNotContain(cache.Completion.matches(cache, data, "sam", false, ranking), x => x.Name == "sample_asset");
        Assert.Equal("Asset.GMSprite", cache.Completion.matches(cache, data, "ren", false, ranking).Single(x => x.Name == "renamed_asset").Category);
        cache.init(null);
    }

    [Theory]
    [InlineData("undefined", "und")]
    [InlineData("noone", "noo")]
    [InlineData("self", "sel")]
    public void language_constants_keep_the_constant_category(string name, string prefix)
    {
        using var data = UndertaleData.CreateNew();
        var cache = new FeatherResourceCache();
        var candidates = cache.Completion.matches(cache, data, prefix, false, new FeatherCompletionRanking());
        Assert.Equal("Constant", candidates.Single(x => x.Name == name).Category);
        cache.init(null);
    }

    [Fact]
    public void normal_and_manual_limits_match_donor()
    {
        using var data = UndertaleData.CreateNew();
        var cache = new FeatherResourceCache();
        var ranking = new FeatherCompletionRanking();
        var local = Enumerable.Range(0, 120).Select(i => new AutocompleteCandidate { Name = "sample" + i, Category = "Local" });
        Assert.Equal(72, cache.Completion.matches(cache, data, "sample", false, ranking, local).Count);
        Assert.Equal(96, cache.Completion.matches(cache, data, "sample", true, ranking, local).Count);
        cache.init(null);
    }
}
