using Xunit;

namespace UndertaleModLibTests;

public class FeatherProfileMigrationTest
{
    [Fact]
    public void missing_private_profile_retains_selection_until_metadata_is_installed()
    {
        var installed = new List<string>(FeatherGameProfiles.Defaults);
        string target = FeatherGameProfiles.DeltaruneTwistedRoute;
        var first = FeatherGameProfiles.sync_selection("DeltaruneTwistedRoute", "", installed);
        Assert.Equal((FeatherGameProfiles.Deltarune, target), first);
        Assert.DoesNotContain(target, installed);
        Assert.Equal(first, FeatherGameProfiles.sync_selection(first.Selected, first.Pending, installed));
        installed.Add(target);
        Assert.Equal((target, ""), FeatherGameProfiles.sync_selection(first.Selected, first.Pending, installed));
        Assert.Equal((target, ""), FeatherGameProfiles.sync_selection(target, "", installed));
    }

    [Fact]
    public void private_profile_fallback_does_not_override_other_selections()
    {
        var installed = new List<string>(FeatherGameProfiles.Defaults) { FeatherGameProfiles.DeltaruneTwistedRoute };
        string pending = FeatherGameProfiles.DeltaruneTwistedRoute;
        Assert.Equal((FeatherGameProfiles.Undertale, ""), FeatherGameProfiles.sync_selection(FeatherGameProfiles.Undertale, pending, installed));
        Assert.Equal(("", ""), FeatherGameProfiles.sync_selection("None", pending, installed));
        Assert.Equal((FeatherGameProfiles.Deltarune, ""), FeatherGameProfiles.sync_selection("Removed public profile", "", installed));
        Assert.Equal((FeatherGameProfiles.Deltarune, ""), FeatherGameProfiles.sync_selection(FeatherGameProfiles.Deltarune, "Removed public profile", installed));
    }

    [Fact]
    public void private_metadata_must_load_before_pending_profile_can_be_restored()
    {
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "private.json");
        try
        {
            string target = FeatherGameProfiles.DeltaruneTwistedRoute;
            Assert.Null(PrivateConfiguration.load(path));
            File.WriteAllText(path, "{\"Profiles\":{}}");
            Assert.Null(PrivateConfiguration.load(path));
            File.WriteAllText(path, """{"Profiles":{"DELTARUNE: Twisted Route":{"Flags":{"3000":"Synthetic flag description"}}}}""");
            var config = PrivateConfiguration.load(path);
            Assert.NotNull(config);
            Assert.Equal("Synthetic flag description", config.Profiles[target].Flags[3000]);
            var installed = FeatherGameProfiles.Defaults.Concat(config.Profiles.Keys).ToList();
            Assert.Equal((target, ""), FeatherGameProfiles.sync_selection(FeatherGameProfiles.Deltarune, target, installed));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
