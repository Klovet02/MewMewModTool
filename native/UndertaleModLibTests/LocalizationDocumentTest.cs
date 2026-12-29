using System;
using System.IO;
using System.Linq;
using System.Text;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class LocalizationDocumentTest
{
    [Fact]
    public void pizza_tower_stages_edits_and_preserves_unrelated_bytes()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(root, "english.txt");
            string original = "# comment\r\nfoo  =  \"old\" # trailing\r\nbar = \"日本語\\n%\"\r\n";
            File.WriteAllText(path, original, new UTF8Encoding(true));
            byte[] bytes = File.ReadAllBytes(path);
            var doc = new loc_doc(path);
            Assert.Equal(@"日本語\n%", doc.Entries[1].Raw);
            doc.edit(0, "renamed", @"new\ntext");
            doc.delete(1);
            doc.add("extra", "test \\\"quote\\\"");
            Assert.True(doc.Dirty);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            doc.save();
            Assert.False(doc.Dirty);
            Assert.Equal("# comment\r\nrenamed  =  \"new\\ntext\" # trailing\r\nextra = \"test \\\"quote\\\"\"\r\n", File.ReadAllText(path));
            Assert.True(File.ReadAllBytes(path).AsSpan().StartsWith(new UTF8Encoding(true).GetPreamble()));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void deltarune_json_preserves_unicode_escapes_and_can_delete_all_keys()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(root, "lang_ja.json");
            string original = "{\r\n  \"日本語\": \"元\\n文\",\r\n  \"keep\" : \"\\u263a\",\r\n  \"last\": \"x\"\r\n}";
            File.WriteAllText(path, original);
            var doc = new loc_doc(path);
            doc.edit(0, "名前", @"新\n文");
            doc.delete(2);
            doc.add("new", "value");
            doc.save();
            Assert.Contains("\"名前\": \"新\\n文\"", File.ReadAllText(path));
            Assert.Contains("\"keep\" : \"\\u263a\"", File.ReadAllText(path));
            Assert.Equal(new[] { "名前", "keep", "new" }, new loc_doc(path).Entries.Select(item => item.Key));
            while (doc.Entries.Count > 0)
                doc.delete(0);
            doc.save();
            Assert.Empty(new loc_doc(path).Entries);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void invalid_edits_and_external_changes_do_not_overwrite_original()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(root, "english.txt");
            File.WriteAllText(path, "first = \"a\"\nsecond = \"b\"\n");
            var doc = new loc_doc(path);
            Assert.Throws<InvalidDataException>(() => doc.edit(0, "invalid key", "dup"));
            Assert.Throws<InvalidDataException>(() => doc.edit(0, "first", "unescaped\"quote"));
            Assert.False(doc.Dirty);
            doc.edit(0, "first", "updated");
            doc.discard();
            Assert.False(doc.Dirty);
            Assert.Equal("a", doc.Entries[0].Raw);
            doc.edit(0, "first", "updated");
            File.WriteAllText(path, "external = \"edit\"\n");
            Assert.Throws<IOException>(() => doc.save());
            Assert.True(doc.Dirty);
            Assert.Equal("external = \"edit\"\n", File.ReadAllText(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void finds_supported_localization_files_in_both_layouts()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var lang = Directory.CreateDirectory(Path.Combine(root, "lang")).FullName;
            var cu = Directory.CreateDirectory(Path.Combine(root, "data", "lang")).FullName;
            var ignored = Directory.CreateDirectory(Path.Combine(root, "lang-new")).FullName;
            foreach (string name in new[] { "lang_en.json", "lang_ja_ch1.json", "english.txt", "japanese.txt", "other.json" })
                File.WriteAllText(Path.Combine(lang, name), "");
            foreach (string name in new[] { "english.txt", "english-mod.txt", "french.txt" })
                File.WriteAllText(Path.Combine(cu, name), "");
            File.WriteAllText(Path.Combine(ignored, "lang_ja.json"), "");
            var found = loc_doc.files(Path.Combine(root, "data.win"));
            Assert.Equal(7, found.Length);
            Assert.DoesNotContain(found, item => item.Path.Contains("lang-new") || item.Path.EndsWith("other.json"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void malformed_documents_are_rejected()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string json = Path.Combine(root, "lang_en.json");
            File.WriteAllText(json, "{\"x\":1}");
            Assert.Throws<InvalidDataException>(() => new loc_doc(json));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("english.txt", "x = \"one\"\nx = \"two\"\nx = \"one\"\ny = \"keep\"\n")]
    [InlineData("lang_en.json", "{\"x\":\"one\",\"x\":\"two\",\"x\":\"one\",\"y\":\"keep\"}")]
    public void duplicate_keys_are_independent_and_preserve_order(string name, string original)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(root, name);
            File.WriteAllText(path, original);
            var doc = new loc_doc(path);
            Assert.Equal(new[] { "one", "two", "one", "keep" }, doc.Entries.Select(item => item.Raw));
            Assert.Equal("changed", doc.edit(2, "x", "changed").Raw);
            Assert.Equal("one", doc.Entries[0].Raw);
            Assert.Equal("two", doc.Entries[1].Raw);
            doc.delete(1);
            doc.edit(2, "x", "keep");
            doc.add("x", "extra");
            Assert.Equal(original, File.ReadAllText(path));
            doc.save();
            var reopened = new loc_doc(path);
            Assert.All(reopened.Entries, item => Assert.Equal("x", item.Key));
            Assert.Equal(new[] { "one", "changed", "keep", "extra" }, reopened.Entries.Select(item => item.Raw));
            reopened.delete(0);
            reopened.delete(1);
            reopened.discard();
            Assert.Equal(new[] { "one", "changed", "keep", "extra" }, reopened.Entries.Select(item => item.Raw));
        }
        finally { Directory.Delete(root, true); }
    }
}
