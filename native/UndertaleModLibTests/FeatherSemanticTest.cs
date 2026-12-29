using System.Globalization;
using UndertaleModTool;
using Xunit;

namespace UndertaleModLibTests;

public class FeatherSemanticTest
{
    [Fact]
    public void donor_semantic_name_index()
    {
        var items = DeltaruneSemanticNameIndex.CaseNames(
            """
            function scr_iteminfo(arg0)
            {
                switch (arg0)
                {
                    case 0:
                        itemnameb = " ";
                        break;
                    case 18:
                        itemnameb = dynamic_name();
                        break;
                    case 3000:
                        itemnameb = stringsetjp("Sample Tea", "サンプルティー");
                        break;
                    case 3001:
                        itemnameb = stringsetloc("New Flavor", "source_1");
                        break;
                    case 3002:
                        switch (global.mode)
                        {
                            case 1:
                                itemnameb = "Not the top-level case";
                                break;
                        }
                        itemnameb = "Real Name";
                        break;
                }
            }
            """, "itemnameb", new Dictionary<int, string> { [18] = "RottenTea", [3002] = "Old Name", [19] = "Stale" });
        Check(items.Count == 5 && items[18] == "RottenTea", "fallback for an existing case");
        Check(items[3000] == "Sample Tea", "English stringsetjp");
        Check(items[3001] == "New Flavor", "stringsetloc");
        Check(items[3002] == "Real Name", "nested case did not get ignored");
        Check(!items.ContainsKey(19), "removed item inherited stale fallback");
        
        var weapons = DeltaruneSemanticNameIndex.CaseNames(
            """
            switch (arg0)
            {
                case 57:
                    weaponnametemp = stringsetloc("Sample Ring", "some_key");
                    if (flag)
                        weaponnametemp = "???";
                    break;
            }
            """, "weaponnametemp", null);
        Check(weapons[57] == "Sample Ring", "first assigned default");
        
        var armor = DeltaruneSemanticNameIndex.CaseNames(
            """
            switch (arg0)
            {
                case 55:
                    armornametemp = stringset("Sample Armor");
                    break;
            }
            """, "armornametemp", null);
        Check(armor[55] == "Sample Armor", "armor name");
        
        var keys = DeltaruneSemanticNameIndex.CaseNames(
            """
            switch (arg0)
            {
                case 2763:
                    tempkeyitemname = stringset("Sample Key");
                    break;
            }
            """, "tempkeyitemname", null);
        Check(keys[2763] == "Sample Key", "key item name");
        
        var light = DeltaruneSemanticNameIndex.LightItemNames(
            """
            global.litemname[0] = " ";
            if (itemid == 700)
                global.litemname[i] = stringset("Sample Glass");
            if (itemid == 701)
                global.litemname[i] = stringset("Sample Figure");
            if (itemid == 702)
                global.litemname[i] = stringsetloc("Another Item", "new_loc");
            """, null);
        Check(light.Count == 4 && light[700] == "Sample Glass" &&
            light[701] == "Sample Figure" && light[702] == "Another Item",
            "light-world item conditional parsing");
        
        var characters = DeltaruneSemanticNameIndex.CharacterNames(
            """
            function scr_initialize_charnames()
            {
                global.charname[1] = stringsetloc("Kris", "sample_loc");
                global.charname[2] = dynamic_name();
                global.charname[5] = stringsetjp("Sample Character", "サンプル");
                global.charname [ 7 ] = "Another Character";
                global.charname[8] = dynamic_name();
                global.charname[i] = "Unknown";
            }
            """, new Dictionary<int, string> { [2] = "Susie", [3] = "Ralsei" });
        Check(characters.Count == 4 && characters[1] == "Kris" &&
            characters[2] == "Susie" && characters[5] == "Sample Character" &&
            characters[7] == "Another Character" && !characters.ContainsKey(3) &&
            !characters.ContainsKey(8), "character name parsing");
        
    }

    [Fact]
    public void donor_plot_export()
    {
        var store = new PlotDescriptionStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        store.GetOverrides("Test", 1)[0m] = "Override";
        store.GetOverrides("Test", 1)[0.125m] = "First line\n日本語";
        store.GetOverrides("Test", 7)[0m] = "Future chapter";
        store.GetOverrides("Other", 1)[0m] = "Other profile";
        store.GetOverrides("Test", 0)[4.5m] = "Undertale override";
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
        using var output = new StringWriter { NewLine = "\n" };
        store.WriteExport(output, "Test", false);
        string text = output.ToString();
        Check(text.StartsWith("Chapter 1\n---------\n0: Override\n0.125: First line\n日本語\n"));
        Check(text.Contains("Chapter 5\n---------\n"));
        Check(text.Contains("Chapter 7\n---------\n0: Future chapter\n"));
        Check(!text.Contains("Other profile") && !text.Contains("UNDERTALE") && !text.Contains("Undertale override"));
        output.GetStringBuilder().Clear();
        store.WriteExport(output, "Test", true);
        text = output.ToString();
        Check(text.StartsWith("UNDERTALE\n---------\n0: New Game\n"));
        Check(text.Contains("4.5: Undertale override\n") && !text.Contains("Chapter "));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void plot_overrides_round_trip_and_reset()
    {
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var store = new PlotDescriptionStore(path);
            store.GetOverrides("Test", 1)[0m] = "Override";
            store.GetOverrides("Test", 1)[0.125m] = "First line\n日本語";
            store.GetOverrides("Other", 1)[0m] = "Other profile";
            store.Save();
            var loaded = new PlotDescriptionStore(path);
            loaded.Load(error => throw error);
            Assert.True(loaded.get("Test", 1, 0.125m, out string description));
            Assert.Equal("First line\n日本語", description);
            Assert.True(loaded.get("Other", 1, 0m, out description));
            Assert.Equal("Other profile", description);
            loaded.GetOverrides("Test", 1).Remove(0m);
            loaded.Save();
            store.Load(error => throw error);
            Assert.True(store.get("Test", 1, 0m, out description));
            Assert.Equal("New Game", description);
            Assert.False(store.GetOverrides("Test", 1).ContainsKey(0m));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void donor_flag_list_rows_and_export()
    {
        int lookups = 0;
        string Resolve(int id, bool tempflag)
        {
            lookups++;
            return id.ToString() + (tempflag ? "T" : "F");
        }
        
        var flags = new FlagListRows(9999, false, Resolve);
        var tempflags = new FlagListRows(2500, true, Resolve);
        Check(flags.Count == 9999);
        Check(tempflags.Count == 2500);
        Check(lookups == 0);
        Check(((FlagListRow)flags[0]).Id == 0);
        var last = (FlagListRow)flags[9998];
        Check(last.Id == 9998 && !last.Tempflag);
        Check(flags.IndexOf(last) == 9998);
        Check(ReferenceEquals(flags[9998], flags[9998]));
        Check(((FlagListRow)tempflags[2499]).Tempflag);
        Check(lookups == 0);
        Check(last.Description == "9998F" && lookups == 1);
        Check(new FlagListRows(null, false, Resolve).Count == 0);
        Check(new FlagListRows(0, true, Resolve).Count == 0);
        Check(new FlagListRows(-100, true, Resolve).Count == 0);
        Check(flags.IndexOf(new FlagListRow(9999, false, Resolve)) == -1);
        Check(flags.IndexOf(new FlagListRow(500, true, Resolve)) == -1);
        Check(!flags.Contains(new FlagListRow(-1, false, Resolve)));
        var copied = new object[2];
        new FlagListRows(2, false, Resolve).CopyTo(copied, 0);
        Check(((FlagListRow)copied[0]).Id == 0 && ((FlagListRow)copied[1]).Id == 1);
        var enumerator = tempflags.GetEnumerator();
        Check(enumerator.MoveNext() && ((FlagListRow)enumerator.Current).Id == 0);
        Check(lookups == 1);
        bool rejected = false;
        try
        {
            _ = flags[9999];
        }
        catch (ArgumentOutOfRangeException)
        {
            rejected = true;
        }
        Check(rejected);
        rejected = false;
        try
        {
            flags.Clear();
        }
        catch (NotSupportedException)
        {
            rejected = true;
        }
        Check(rejected);
        
        using (var output = new System.IO.StringWriter { NewLine = "\n" })
        {
            FlagListExport.Write(output, 3, new System.Collections.Generic.Dictionary<int, string>
            {
                [1] = "First line\n日本語",
                [0] = " ",
                [5000] = "Extended flag"
            }, null, new System.Collections.Generic.Dictionary<int, string> { [2] = "Temporary" });
            Check(output.ToString() == "Flags\n-----\n0: Unused\n1: First line\n日本語\n2: Unused\n5000: Extended flag\n\nTempflags\n---------\n2: Temporary\n");
        }
    }

    [Fact]
    public void donor_flag_range_detection()
    {
        var examples = DeltaruneFlagArrayRangeDetector.Detect(new[]
        {
            "for (i = 0; i < 2500; i += 1)\n    global.tempflag[i] = 0;",
            "for (i = 0; i < 9999; i += 1)\n    global.flag[i] = 0;"
        });
        Check(examples.FlagCount == 9999);
        Check(examples.TempflagCount == 2500);
        
        var braced = DeltaruneFlagArrayRangeDetector.Detect(new[]
        {
            "for (var j = 0; j <= 49; ++j) { global.flag[j] = 0; }",
            "for (k=0;k<3;k++) {\n global.tempflag[k]=0;\n }"
        });
        Check(braced.FlagCount == 50);
        Check(braced.TempflagCount == 3);
        
        var multiple = DeltaruneFlagArrayRangeDetector.Detect(new[]
        {
            "for (a=0; a<8; a++) global.flag[a] = 0;",
            "for (b=0; b<16; b=b+1) global.flag[b] = 0;",
            "for (c=0; c<2; c++) global.tempflag[c] = 0;"
        });
        Check(multiple.FlagCount == 16);
        Check(multiple.TempflagCount == 2);
        
        string fake = "// for (i=0;i<800;i++) global.flag[i]=0;\n" +
            "/* for (i=0;i<900;i++) global.flag[i]=0; */\n" +
            "var s = \"for (i=0;i<1000;i++) global.flag[i]=0;\";\n" +
            "var t = @\"for (i=0;i<1100;i++) global.flag[i]=0;\";";
        Check(DeltaruneFlagArrayRangeDetector.Detect(new[] { fake }).FlagCount == null);
        
        string[] unsupported =
        {
            "for (i=0;i<global.maxtempflag;i++) global.tempflag[i]=0;",
            "for (i=1;i<100;i++) global.flag[i]=0;",
            "for (i=0;i<100;i+=2) global.flag[i]=0;",
            "for (i=0;i<100;i++) global.flag[j]=0;",
            "for (i=0;i<100;i++) if (ready) global.flag[i]=0;",
            "for (i=0;i<100;i++) { if (ready) global.flag[i]=0; }",
            "for (i=0;i<100;i++) { global.flag[i]=0; break; }",
            "for (i=0;i<=2147483647;i++) global.flag[i]=0;",
            "for (i=0;i<0;i++) global.flag[i]=0;"
        };
        foreach (string source in unsupported)
            Check(DeltaruneFlagArrayRangeDetector.Detect(new[] { source }).FlagCount == null &&
                DeltaruneFlagArrayRangeDetector.Detect(new[] { source }).TempflagCount == null);
        Check(DeltaruneFlagArrayRangeDetector.Detect(null).FlagCount == null);
        Check(DeltaruneFlagArrayRangeDetector.Detect(Array.Empty<string>()).TempflagCount == null);
    }

    private static void Check(bool result, string message = "Donor plot export check") => Assert.True(result, message);
}
