using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

using Xunit;

namespace UndertaleModLibTests.AssetBrowser;

public class DroppedAssetFolderSmoke
{
    [Fact]
    public void Main()
    {
        static void Check(bool result, string name)
        {
            if (!result) throw new Exception(name);
            Console.WriteLine("PASS " + name);
        }

        static void Reject(Action action, string name)
        {
            bool rejected = false;
            try { action(); }
            catch (InvalidDataException) { rejected = true; }
            catch (IOException) { rejected = true; }
            Check(rejected, name);
        }

        string root = Directory.CreateTempSubdirectory("mewmew-drop-test-").FullName;
        try
        {
            void Put(string path, string content = "")
            {
                string full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full));
                File.WriteAllText(full, content);
            }
            string Meta(string type, string name) =>
                "{\"format\":\"MewMewModTool.AssetPackage\",\"assetType\":\"" + type + "\",\"name\":\"" + name + "\"}";
            Put("gml/wrapper/gml_GlobalScript_test.gml", "return 1;");
            var code = DroppedAssetFolder.Detect(Path.Combine(root, "gml"));
            Check(code.Type == DroppedAssetFolder.Kind.Code && Path.GetFileName(code.Folder) == "wrapper",
                "wrapped GML folder detected");
            Put("objects/wrapper/obj_test/metadata.json", Meta("object", "obj_test"));
            Put("objects/wrapper/obj_test/Code/gml_Object_obj_test_Create_0.gml");
            var obj = DroppedAssetFolder.Detect(Path.Combine(root, "objects"));
            Check(obj.Type == DroppedAssetFolder.Kind.Object && Path.GetFileName(obj.Folder) == "obj_test",
                "object package detected before loose GML");
            Put("sprites/wrapper/spr_test/metadata.json", Meta("sprite", "spr_test"));
            Put("sprites/wrapper/spr_test/Sprites/spr_test_0.png");
            Put("sprites/wrapper/spr_test/Masks/spr_test_mask_0.png");
            var sprite = DroppedAssetFolder.Detect(Path.Combine(root, "sprites"));
            Check(sprite.Type == DroppedAssetFolder.Kind.SpritePackage && sprite.Files.Length == 0 &&
                Path.GetFileName(sprite.Folder) == "spr_test", "sprite metadata and masks preserved as a package");
            Put("rooms/wrapper/room_test/metadata.json", Meta("room", "room_test"));
            Put("rooms/wrapper/room_test/Code/gml_RoomCC_room_test_Create.gml");
            var room = DroppedAssetFolder.Detect(Path.Combine(root, "rooms"));
            Check(room.Type == DroppedAssetFolder.Kind.RoomPackage && Path.GetFileName(room.Folder) == "room_test",
                "room package detected before loose GML");
            Put("media/nested/spr_test.png");
            Check(DroppedAssetFolder.Detect(Path.Combine(root, "media")).Type == DroppedAssetFolder.Kind.Media,
                "loose media folder detected");
            Put("media/snd_test.ogg");
            Reject(() => DroppedAssetFolder.Detect(Path.Combine(root, "media")), "mixed media folder rejected");
            Put("gml/other/test.gml");
            Reject(() => DroppedAssetFolder.Detect(Path.Combine(root, "gml")), "ambiguous GML folders rejected");
            string archive = Path.Combine(root, "test.zip");
            ZipFile.CreateFromDirectory(Path.Combine(root, "sprites"), archive);
            string extracted = Directory.CreateDirectory(Path.Combine(root, "extracted")).FullName;
            DroppedAssetFolder.Extract(archive, extracted);
            Check(DroppedAssetFolder.Detect(extracted).Type == DroppedAssetFolder.Kind.SpritePackage,
                "zipped sprite package round trip");
            void BadZip(string entry, string name)
            {
                string zip = Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip");
                using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                using (var writer = new StreamWriter(z.CreateEntry(entry).Open()))
                    writer.Write("x");
                string target = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
                Reject(() => DroppedAssetFolder.Extract(zip, target), name);
            }
            BadZip("../escape.gml", "parent traversal rejected");
            BadZip("folder\\..\\escape.gml", "backslash traversal rejected");
            BadZip("C:/escape.gml", "drive path rejected");
            BadZip("folder/CON.png", "Windows device names rejected");
            BadZip("file.png:stream", "alternate data streams rejected");
            Check(!File.Exists(Path.Combine(root, "escape.gml")), "no escaped output");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
