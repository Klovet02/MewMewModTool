using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class HelpFilesTest
{
    [Fact]
    public void read_checks_disk_each_time()
    {
        string root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string folder = help_files.folder(root);
        Directory.CreateDirectory(folder);
        try
        {
            Assert.Null(help_files.read(root, "settings"));
            string file = Path.Combine(folder, "settings.md");
            File.WriteAllText(file, "# Settings");
            Assert.Equal("# Settings", help_files.read(root, "settings"));
            File.WriteAllText(file, "# Revised settings");
            Assert.Equal("# Revised settings", help_files.read(root, "settings"));
            File.Delete(file);
            Assert.Null(help_files.read(root, "settings"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("../settings.md")]
    [InlineData("..\\settings.md")]
    [InlineData("C:settings.md")]
    [InlineData("/settings.md")]
    [InlineData("settings.json")]
    [InlineData("settings.exe")]
    [InlineData("")]
    public void rejects_non_article_paths(string filename)
    {
        Assert.Null(help_files.path("app", filename));
    }

    [Fact]
    public void image_is_in_help_folder()
    {
        Assert.Equal(Path.Combine("app", "assets", "help", "settings.png"), help_files.path("app", "settings.png"));
    }
}
