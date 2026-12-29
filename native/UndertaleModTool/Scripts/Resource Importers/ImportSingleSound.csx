using System.Windows.Forms;
using System.Drawing;
using System.Runtime.InteropServices;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UndertaleModLib;
using UndertaleModLib.Models;
using UndertaleModLib.Util;
using static UndertaleModLib.Models.UndertaleSound;
using static UndertaleModLib.UndertaleData;
EnsureDataLoaded();

UndertaleEmbeddedAudio audioFile = null;
int audioID = -1;
int audioGroupID = -1;
int embAudioID = -1;
bool usesAGRP = (Data.AudioGroups.Count > 0);

if (!usesAGRP)
{
    ScriptWarning("This game doesn't use audiogroups.\nImporting to external audiogroups is disabled.");
}

string[] droppedFiles = NativeImporterScriptCache.get_dropped_files("ImportSingleSound.csx");
string soundPath = droppedFiles != null ? droppedFiles.Single() : PromptLoadFile("", "Sound files (*.WAV;*.OGG)|*.WAV;*.OGG");
if (string.IsNullOrEmpty(soundPath))
{
    return;
}

string reviewName = Path.GetFileNameWithoutExtension(soundPath);
bool reviewExists = Data.Sounds.ByName(reviewName) != null;
MewMewImportReview.pick(new List<MewMewImportItem>
{
    new MewMewImportItem
    {
        Name = reviewName,
        Kind = "Sound",
        Action = reviewExists ? "Replace" : "Create",
        Details = Path.GetExtension(soundPath).ToUpperInvariant(),
        Source = soundPath,
        Key = soundPath,
        Preview = () => "Sound: " + reviewName + Environment.NewLine + "Source: " + soundPath
    }
}, "Review Sound Import", "Review the selected sound before importing it.");

// Determine basic sound name properties.
string filename = Path.GetFileName(soundPath);
string soundName = Path.GetFileNameWithoutExtension(soundPath);
bool isOGG = Path.GetExtension(soundPath).ToLower() == ".ogg";
bool embedSound = false;
bool decodeLoad = false;
if (isOGG)
{
    embedSound = ScriptQuestion("Your sound appears to be an OGG.\nNo - keep it external\nYes - embed sound into the game (use responsibly!)");
    decodeLoad = false;
    if (embedSound)
    {
        decodeLoad = ScriptQuestion("Do you want to Uncompress this sound on load? (Higher Memory, low CPU)");
    }
}
else
{
    // How can a .wav be external?
    embedSound = true;
    decodeLoad = false;
}
if (droppedFiles != null && isOGG && !embedSound)
{
    string externalPath = Paths.JoinVerifyWithinDirectory(Path.GetDirectoryName(FilePath), filename);
    if (!string.Equals(Path.GetFullPath(soundPath), Path.GetFullPath(externalPath), StringComparison.OrdinalIgnoreCase))
        File.Copy(soundPath, externalPath, false);
}
string audioGroupName = "";
string folderName = Path.GetFileName(Path.GetDirectoryName(soundPath));
bool needAGRP = false;
    
// Search for an existing sound with the given name.
UndertaleSound existingSound = null;
bool replaceSoundPropertiesCheck = false;
for (int i = 0; i < Data.Sounds.Count; i++)
{
    if (Data.Sounds[i]?.Name?.Content == soundName)
    {
        existingSound = Data.Sounds[i];
        replaceSoundPropertiesCheck = ScriptQuestion($"Sound \"{existingSound.Name.Content}\" already exists in the game; it will be replaced instead of added. Would you like to replace the sound properties as well?");
        break;
    }
}

// Try to find an audiogroup, when not updating an existing sound.
if (embedSound && usesAGRP && existingSound is null)
{
    needAGRP = ScriptQuestion($"Your last folder name is \"{folderName}\".\nDo you want to treat it as the name of the sound's audiogroup?\n(Answer No to use \"audiogroup_default\" instead)");
}
if (needAGRP && usesAGRP && embedSound)
{
    audioGroupName = folderName;

    // Find the audio group we need.
    for (int i = 0; i < Data.AudioGroups.Count; i++)
    {
        if (Data.AudioGroups[i]?.Name?.Content == audioGroupName)
        {
            audioGroupID = i;
            break;
        }
    }
    if (audioGroupID == -1)
    {
        // Still -1? Create a new one...
        File.WriteAllBytes(Paths.JoinVerifyWithinDirectory(Path.GetDirectoryName(FilePath), $"audiogroup{Data.AudioGroups.Count}.dat"), Convert.FromBase64String("Rk9STQwAAABBVURPBAAAAAAAAAA="));
        UndertaleAudioGroup newAudioGroup = new()
        {
            Name = Data.Strings.MakeString(audioGroupName),
        };
        Data.AudioGroups.Add(newAudioGroup);
    }
}

// If this is an existing sound, use its audio group ID.
if (existingSound is not null)
{
    audioGroupID = existingSound.GroupID;
}

// If the audiogroup ID is for the builtin audiogroup ID, it's embedded in the main data file and doesn't need to be loaded.
if (audioGroupID == Data.GetBuiltinSoundGroupID())
{
    needAGRP = false;
}
       
// Create embedded audio entry if required.
UndertaleEmbeddedAudio soundData = null;
if ((embedSound && !needAGRP) || needAGRP)
{
    soundData = new UndertaleEmbeddedAudio() { Data = File.ReadAllBytes(soundPath) };
    Data.EmbeddedAudio.Add(soundData);
    if (existingSound is not null)
    {
        Data.EmbeddedAudio.Remove(existingSound.AudioFile);
    }
    embAudioID = Data.EmbeddedAudio.Count - 1;
}

// Update external audio group file if required.
if (needAGRP)
{
    // Load audiogroup into memory.
    UndertaleData audioGroupDat;
    string relativeAudioGroupPath;
    if (audioGroupID < Data.AudioGroups.Count && Data.AudioGroups[audioGroupID] is UndertaleAudioGroup { Path.Content: string customRelativePath })
    {
        relativeAudioGroupPath = customRelativePath;
    }
    else
    {
        relativeAudioGroupPath = $"audiogroup{audioGroupID}.dat";
    }
    string audioGroupPath = Paths.JoinVerifyWithinDirectory(Path.GetDirectoryName(FilePath), relativeAudioGroupPath);
    using (FileStream audioGroupReadStream = new(audioGroupPath, FileMode.Open, FileAccess.Read))
    {
        audioGroupDat = UndertaleIO.Read(audioGroupReadStream);
    }

    // Add the EmbeddedAudio entry to the audiogroup data.
    audioGroupDat.EmbeddedAudio.Add(soundData);
    if (existingSound is not null)
    {
        audioGroupDat.EmbeddedAudio.Remove(existingSound.AudioFile);
    }
    audioID = audioGroupDat.EmbeddedAudio.Count - 1;

    // Write audio group back to disk.
    using FileStream audioGroupWriteStream = new(audioGroupPath, FileMode.Create);
    UndertaleIO.Write(audioGroupWriteStream, audioGroupDat);
}

// Determine sound flags.
UndertaleSound.AudioEntryFlags flags = UndertaleSound.AudioEntryFlags.Regular;
if (isOGG && embedSound && decodeLoad)
{
    // OGG, embed, decode on load.
    flags = UndertaleSound.AudioEntryFlags.IsEmbedded | UndertaleSound.AudioEntryFlags.IsCompressed | UndertaleSound.AudioEntryFlags.Regular;
}
if (isOGG && embedSound && !decodeLoad)
{
    // OGG, embed, not decode on load.
    flags = UndertaleSound.AudioEntryFlags.IsCompressed | UndertaleSound.AudioEntryFlags.Regular;
}
if (!isOGG)
{
    // WAV, always embed.
    flags = UndertaleSound.AudioEntryFlags.IsEmbedded | UndertaleSound.AudioEntryFlags.Regular;
}
if (isOGG && !embedSound)
{
    // OGG, external.
    flags = UndertaleSound.AudioEntryFlags.Regular;
    audioID = -1;
}
    
// Determine final embedded audio reference (or null).
UndertaleEmbeddedAudio finalAudioReference = null;
if (!embedSound)
{
    finalAudioReference = null;
}
if (embedSound && !needAGRP)
{
    finalAudioReference = Data.EmbeddedAudio[embAudioID];
}
if (embedSound && needAGRP)
{
    finalAudioReference = null;
}
    
// Determine final audio group reference (or null).
UndertaleAudioGroup finalGroupReference = null;
if (!usesAGRP)
{
    finalGroupReference = null;
}
else
{
    finalGroupReference = needAGRP ? Data.AudioGroups[audioGroupID] : Data.AudioGroups[Data.GetBuiltinSoundGroupID()];
}
    
// Update/create actual sound asset.
if (existingSound is null)
{
    UndertaleSound newSound = new()
    {
        Name = Data.Strings.MakeString(soundName),
        Flags = flags,
        Type = isOGG ? Data.Strings.MakeString(".ogg") : Data.Strings.MakeString(".wav"),
        File = Data.Strings.MakeString(filename),
        Effects = 0,
        Volume = 1.0f,
        Pitch = 1.0f,
        AudioID = audioID,
        AudioFile = finalAudioReference,
        AudioGroup = finalGroupReference,
        GroupID = needAGRP ? audioGroupID : Data.GetBuiltinSoundGroupID()
    };
    Data.Sounds.Add(newSound);
    Project?.MarkAssetForExport(newSound);
    MainWindow.show_imported_sound(newSound);
}
else if (replaceSoundPropertiesCheck)
{
    existingSound.Flags = flags;
    existingSound.Type = isOGG ? Data.Strings.MakeString(".ogg") : Data.Strings.MakeString(".wav");
    existingSound.File = Data.Strings.MakeString(filename);
    existingSound.Effects = 0;
    existingSound.Volume = 1.0f;
    existingSound.Pitch = 1.0f;
    existingSound.AudioID = audioID;
    existingSound.AudioFile = finalAudioReference;
    existingSound.AudioGroup = finalGroupReference;
    existingSound.GroupID = needAGRP ? audioGroupID : Data.GetBuiltinSoundGroupID();
    Project?.MarkAssetForExport(existingSound);
    MainWindow.show_imported_sound(existingSound);
}
else
{
    existingSound.AudioFile = finalAudioReference;
    existingSound.AudioID = audioID;
    Project?.MarkAssetForExport(existingSound);
    MainWindow.show_imported_sound(existingSound);
}
    
ScriptMessage("Sound added successfully!");

public sealed class MewMewImportItem
{
    public string Name;
    public string Kind;
    public string Action;
    public string Details;
    public string Source;
    public string Key;
    public Func<string> Preview;
}

public static class MewMewImportReview
{
    public static List<MewMewImportItem> pick(List<MewMewImportItem> items, string title, string description)
    {
        if (items.Count == 0)
            throw new ScriptCancelledException("No importable resources were found.");
        var selected = GitCollaborationWindow.review_media_import(
            title, Path.GetDirectoryName(items[0].Source),
            items.Select(item => item.Name).ToArray(),
            items.Select(item => item.Kind + " | " + item.Details).ToArray(),
            items.Select(item => item.Action).ToArray(),
            items.Select(item => item.Preview ?? (() => item.Details)).ToArray(),
            items.Select(item => new[] { item.Source }).ToArray(),
            new int[items.Count], null, null);
        if (selected is null)
            throw new ScriptCancelledException("Import cancelled.");
        if (selected.Length == 0)
            throw new ScriptCancelledException("No resources were selected.");
        return selected.Select(index => items[index]).ToList();
    }
}
