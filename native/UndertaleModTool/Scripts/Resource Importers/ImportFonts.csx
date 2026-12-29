using System.Windows.Forms;
using System.Drawing;
using System.Runtime.InteropServices;
//Texture packer by Samuel Roy
// Uses code from https://github.com/mfascia/TexturePacker

using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UndertaleModLib.Util;
using ImageMagick;
using ImageMagick.Drawing;

EnsureDataLoaded();

string importFolder = PromptChooseDirectory();
if (importFolder is null)
{
    throw new ScriptCancelledException("The import folder was not set.");
}

string[] fontPngs = Directory.GetFiles(importFolder, "*.png", SearchOption.AllDirectories);
List<MewMewImportItem> fontCandidates = new List<MewMewImportItem>();
foreach (string file in fontPngs.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
{
    string name = Path.GetFileNameWithoutExtension(file);
    string csvPath = Path.Combine(importFolder, "glyphs_" + name + ".csv");
    fontCandidates.Add(new MewMewImportItem
    {
        Name = name,
        Kind = "Font",
        Action = Data.Fonts.ByName(name) == null ? "Create" : "Replace",
        Details = File.Exists(csvPath) ? "PNG + glyph CSV" : "Missing glyph CSV",
        Source = file,
        Key = file,
        Preview = () => File.Exists(csvPath) ? string.Join(Environment.NewLine, File.ReadLines(csvPath).Take(24)) : "Missing: " + csvPath
    });
}
List<string> chosenFontPngs = MewMewImportReview.pick(fontCandidates, "Review Fonts Import", "Select fonts to import. Each selected font requires its glyph CSV.").Select(x => x.Key).ToList();
foreach (string file in chosenFontPngs)
{
    string csvPath = Path.Combine(importFolder, "glyphs_" + Path.GetFileNameWithoutExtension(file) + ".csv");
    if (!File.Exists(csvPath)) throw new ScriptException("Missing glyph data: " + csvPath);
}

string packagerDirPath = Path.Join(ExePath, "Packager");
string sourcePath = importFolder;
string searchPattern = "*.png";
string outName = Path.Join(packagerDirPath, "atlas.txt");
int textureSize = 2048;
int border = 2;
bool debug = false;

Directory.CreateDirectory(packagerDirPath);
Packer packer = new Packer();
packer.process_selected(chosenFontPngs, textureSize, border, debug);
packer.save_atlases(outName);

int lastTextPage = Data.EmbeddedTextures.Count - 1;
int lastTextPageItem = Data.TexturePageItems.Count - 1;

string prefix = Path.Join(Path.GetDirectoryName(outName), Path.GetFileNameWithoutExtension(outName));
int atlasCount = 0;
foreach (Atlas atlas in packer.Atlasses)
{
    string atlasName = $"{prefix}{atlasCount:000}.png";
    UndertaleEmbeddedTexture texture = new UndertaleEmbeddedTexture();
    texture.Name = new UndertaleString($"Texture {++lastTextPage}");
    texture.TextureData.Image = GMImage.FromPng(File.ReadAllBytes(atlasName)); // TODO: generate other formats
    Data.EmbeddedTextures.Add(texture);
    foreach (Node n in atlas.Nodes)
    {
        if (n.Texture != null)
        {
            UndertaleTexturePageItem texturePageItem = new UndertaleTexturePageItem();
            texturePageItem.Name = new UndertaleString($"PageItem {++lastTextPageItem}");
            texturePageItem.SourceX = (ushort)n.Bounds.X;
            texturePageItem.SourceY = (ushort)n.Bounds.Y;
            texturePageItem.SourceWidth = (ushort)n.Bounds.Width;
            texturePageItem.SourceHeight = (ushort)n.Bounds.Height;
            texturePageItem.TargetX = 0;
            texturePageItem.TargetY = 0;
            texturePageItem.TargetWidth = (ushort)n.Bounds.Width;
            texturePageItem.TargetHeight = (ushort)n.Bounds.Height;
            texturePageItem.BoundingWidth = (ushort)n.Bounds.Width;
            texturePageItem.BoundingHeight = (ushort)n.Bounds.Height;
            texturePageItem.TexturePage = texture;
            Data.TexturePageItems.Add(texturePageItem);
            string spriteName = Path.GetFileNameWithoutExtension(n.Texture.Source);

            UndertaleFont font = null;
            font = Data.Fonts.ByName(spriteName);

            if (font == null)
            {
                UndertaleString fontUTString = Data.Strings.MakeString(spriteName);
                UndertaleFont newFont = new UndertaleFont();
                newFont.Name = fontUTString;

                update_font(newFont);
                newFont.Texture = texturePageItem;
                Data.Fonts.Add(newFont);
                continue;
            }

            update_font(font);
            font.Texture = texturePageItem;
            UndertaleSprite.TextureEntry texentry = new UndertaleSprite.TextureEntry();
            texentry.Texture = texturePageItem;
        }
    }
    atlasCount++;
}



HideProgressBar();
ScriptMessage("Import Complete!");

public void update_font(UndertaleFont newFont)
{
    using (StreamReader reader = new StreamReader(UndertaleModLib.Util.Paths.JoinVerifyWithinDirectory(sourcePath, $"glyphs_{newFont.Name.Content}.csv")))
    {
        newFont.Glyphs.Clear();
        string line;
        int head = 0;
        bool hadError = false;
        while ((line = reader.ReadLine()) != null)
        {
            string[] s = line.Split(';');

            // Skip blank lines like ";;;;;;;"
            if (s.All(x => x.Length == 0))
                continue;

            try
            {
                if (head == 1)
                {
                    newFont.RangeStart = UInt16.Parse(s[0]);
                    head++;
                }

                if (head == 0)
                {
                    String namae = s[0].Replace("\"", "");
                    newFont.DisplayName = Data.Strings.MakeString(namae);
                    newFont.EmSize = UInt16.Parse(s[1]);
                    newFont.Bold = Boolean.Parse(s[2]);
                    newFont.Italic = Boolean.Parse(s[3]);
                    newFont.Charset = Byte.Parse(s[4]);
                    newFont.AntiAliasing = Byte.Parse(s[5]);
                    newFont.ScaleX = UInt16.Parse(s[6]);
                    newFont.ScaleY = UInt16.Parse(s[7]);
                    head++;
                }

                if (head > 1)
                {
                    newFont.Glyphs.Add(new UndertaleFont.Glyph()
                    {
                        Character = UInt16.Parse(s[0]),
                        SourceX = UInt16.Parse(s[1]),
                        SourceY = UInt16.Parse(s[2]),
                        SourceWidth = UInt16.Parse(s[3]),
                        SourceHeight = UInt16.Parse(s[4]),
                        Shift = Int16.Parse(s[5]),
                        Offset = Int16.Parse(s[6]),
                    });
                    newFont.RangeEnd = UInt32.Parse(s[0]);
                }
            }
            catch
            {
                hadError = true;
            }
        }

        if (hadError)
        {
            ScriptError($"File \"glyphs_{newFont.Name.Content}.csv\" contained some invalid data.", "Format error", false);
            hadError = false;
        }
    }
}

public struct Rectangle
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Height { get; set; }
    public int Width { get; set; }

    public void set_size(int width, int height)
    {
        Width = width;
        Height = height;
    }
}

public class TextureInfo
{
    public string Source;
    public int Width;
    public int Height;
}

public enum SplitType
{
    Horizontal,
    Vertical,
}

public enum BestFitHeuristic
{
    Area,
    MaxOneAxis,
}

public class Node
{
    public Rectangle Bounds;
    public TextureInfo Texture;
    public SplitType SplitType;
}

public class Atlas
{
    public int Width;
    public int Height;
    public List<Node> Nodes;
}

public class Packer
{
    public List<TextureInfo> SourceTextures;
    public StringWriter Log;
    public StringWriter Error;
    public int Padding;
    public int AtlasSize;
    public bool DebugMode;
    public BestFitHeuristic FitHeuristic;
    public List<Atlas> Atlasses;

    public Packer()
    {
        SourceTextures = new List<TextureInfo>();
        Log = new StringWriter();
        Error = new StringWriter();
    }

    public void process_selected(IEnumerable<string> selectedFiles, int _AtlasSize, int _Padding, bool _DebugMode)
    {
        Padding = _Padding;
        AtlasSize = _AtlasSize;
        DebugMode = _DebugMode;
        SourceTextures.Clear();
        foreach (string file in selectedFiles)
        {
            (int width, int height) = TextureWorker.GetImageSizeFromFile(file);
            if (width > AtlasSize || height > AtlasSize)
                throw new ScriptException("Font image exceeds atlas dimensions: " + file);
            SourceTextures.Add(new TextureInfo { Source = file, Width = width, Height = height });
        }
        build_atlases(_AtlasSize);
    }

    public void process(string _SourceDir, string _Pattern, int _AtlasSize, int _Padding, bool _DebugMode)
    {
        Padding = _Padding;
        AtlasSize = _AtlasSize;
        DebugMode = _DebugMode;
        //1: scan for all the textures we need to pack
        scan_textures(_SourceDir, _Pattern);
        build_atlases(_AtlasSize);
    }

    private void build_atlases(int _AtlasSize)
    {
        List<TextureInfo> textures = new List<TextureInfo>();
        textures = SourceTextures.ToList();
        //2: generate as many atlasses as needed (with the latest one as small as possible)
        Atlasses = new List<Atlas>();
        while (textures.Count > 0)
        {
            Atlas atlas = new Atlas();
            atlas.Width = _AtlasSize;
            atlas.Height = _AtlasSize;
            List<TextureInfo> leftovers = layout_atlas(textures, atlas);
            if (leftovers.Count == 0)
            {
                // we reached the last atlas. Check if this last atlas could have been twice smaller
                while (leftovers.Count == 0)
                {
                    atlas.Width /= 2;
                    atlas.Height /= 2;
                    leftovers = layout_atlas(textures, atlas);
                }
                // we need to go 1 step larger as we found the first size that is to small
                atlas.Width *= 2;
                atlas.Height *= 2;
                leftovers = layout_atlas(textures, atlas);
            }
            Atlasses.Add(atlas);
            textures = leftovers;
        }
    }

    public void save_atlases(string _Destination)
    {
        int atlasCount = 0;
        string prefix = Path.Join(Path.GetDirectoryName(_Destination), Path.GetFileNameWithoutExtension(_Destination));
        string descFile = _Destination;
        StreamWriter tw = new StreamWriter(_Destination);
        tw.WriteLine("source_tex, atlas_tex, x, y, width, height");
        foreach (Atlas atlas in Atlasses)
        {
            string atlasName = $"{prefix}{atlasCount:000}.png";
            //1: Save images
            using MagickImage img = create_atlas_image(atlas);
            img.Write(atlasName, MagickFormat.Png);
            //2: save description in file
            foreach (Node n in atlas.Nodes)
            {
                if (n.Texture != null)
                {
                    tw.Write(n.Texture.Source + ", ");
                    tw.Write(atlasName + ", ");
                    tw.Write((n.Bounds.X).ToString() + ", ");
                    tw.Write((n.Bounds.Y).ToString() + ", ");
                    tw.Write((n.Bounds.Width).ToString() + ", ");
                    tw.WriteLine((n.Bounds.Height).ToString());
                }
            }
            ++atlasCount;
        }
        tw.Close();
        tw = new StreamWriter(prefix + ".log");
        tw.WriteLine("--- LOG -------------------------------------------");
        tw.WriteLine(Log.ToString());
        tw.WriteLine("--- ERROR -----------------------------------------");
        tw.WriteLine(Error.ToString());
        tw.Close();
    }

    private void scan_textures(string _Path, string _Wildcard)
    {
        DirectoryInfo di = new DirectoryInfo(_Path);
        FileInfo[] files = di.GetFiles(_Wildcard, SearchOption.AllDirectories);
        foreach (FileInfo fi in files)
        {
            (int imgWidth, int imgHeight) = TextureWorker.GetImageSizeFromFile(fi.FullName);
            if (imgWidth <= AtlasSize && imgHeight <= AtlasSize)
            {
                TextureInfo ti = new TextureInfo();

                ti.Source = fi.FullName;
                ti.Width = imgWidth;
                ti.Height = imgHeight;

                SourceTextures.Add(ti);

                Log.WriteLine("Added " + fi.FullName);
            }
            else
            {
                Error.WriteLine(fi.FullName + " is too large to fix in the atlas. Skipping!");
            }
        }
    }

    private void split_horizontal(Node _ToSplit, int _Width, int _Height, List<Node> _List)
    {
        Node n1 = new Node();
        n1.Bounds.X = _ToSplit.Bounds.X + _Width + Padding;
        n1.Bounds.Y = _ToSplit.Bounds.Y;
        n1.Bounds.Width = _ToSplit.Bounds.Width - _Width - Padding;
        n1.Bounds.Height = _Height;
        n1.SplitType = SplitType.Vertical;
        Node n2 = new Node();
        n2.Bounds.X = _ToSplit.Bounds.X;
        n2.Bounds.Y = _ToSplit.Bounds.Y + _Height + Padding;
        n2.Bounds.Width = _ToSplit.Bounds.Width;
        n2.Bounds.Height = _ToSplit.Bounds.Height - _Height - Padding;
        n2.SplitType = SplitType.Horizontal;
        if (n1.Bounds.Width > 0 && n1.Bounds.Height > 0)
            _List.Add(n1);
        if (n2.Bounds.Width > 0 && n2.Bounds.Height > 0)
            _List.Add(n2);
    }

    private void split_vertical(Node _ToSplit, int _Width, int _Height, List<Node> _List)
    {
        Node n1 = new Node();
        n1.Bounds.X = _ToSplit.Bounds.X + _Width + Padding;
        n1.Bounds.Y = _ToSplit.Bounds.Y;
        n1.Bounds.Width = _ToSplit.Bounds.Width - _Width - Padding;
        n1.Bounds.Height = _ToSplit.Bounds.Height;
        n1.SplitType = SplitType.Vertical;
        Node n2 = new Node();
        n2.Bounds.X = _ToSplit.Bounds.X;
        n2.Bounds.Y = _ToSplit.Bounds.Y + _Height + Padding;
        n2.Bounds.Width = _Width;
        n2.Bounds.Height = _ToSplit.Bounds.Height - _Height - Padding;
        n2.SplitType = SplitType.Horizontal;
        if (n1.Bounds.Width > 0 && n1.Bounds.Height > 0)
            _List.Add(n1);
        if (n2.Bounds.Width > 0 && n2.Bounds.Height > 0)
            _List.Add(n2);
    }

    private TextureInfo find_best_fit(Node _Node, List<TextureInfo> _Textures)
    {
        TextureInfo bestFit = null;
        float nodeArea = _Node.Bounds.Width * _Node.Bounds.Height;
        float maxCriteria = 0.0f;
        foreach (TextureInfo ti in _Textures)
        {
            switch (FitHeuristic)
            {
                // Max of Width and Height ratios
                case BestFitHeuristic.MaxOneAxis:
                    if (ti.Width <= _Node.Bounds.Width && ti.Height <= _Node.Bounds.Height)
                    {
                        float wRatio = (float)ti.Width / (float)_Node.Bounds.Width;
                        float hRatio = (float)ti.Height / (float)_Node.Bounds.Height;
                        float ratio = wRatio > hRatio ? wRatio : hRatio;
                        if (ratio > maxCriteria)
                        {
                            maxCriteria = ratio;
                            bestFit = ti;
                        }
                    }
                    break;
                // Maximize Area coverage
                case BestFitHeuristic.Area:
                    if (ti.Width <= _Node.Bounds.Width && ti.Height <= _Node.Bounds.Height)
                    {
                        float textureArea = ti.Width * ti.Height;
                        float coverage = textureArea / nodeArea;
                        if (coverage > maxCriteria)
                        {
                            maxCriteria = coverage;
                            bestFit = ti;
                        }
                    }
                    break;
            }
        }
        return bestFit;
    }

    private List<TextureInfo> layout_atlas(List<TextureInfo> _Textures, Atlas _Atlas)
    {
        List<Node> freeList = new List<Node>();
        List<TextureInfo> textures = new List<TextureInfo>();
        _Atlas.Nodes = new List<Node>();
        textures = _Textures.ToList();
        Node root = new Node();
        root.Bounds.set_size(_Atlas.Width, _Atlas.Height);
        root.SplitType = SplitType.Horizontal;
        freeList.Add(root);
        while (freeList.Count > 0 && textures.Count > 0)
        {
            Node node = freeList[0];
            freeList.RemoveAt(0);
            TextureInfo bestFit = find_best_fit(node, textures);
            if (bestFit != null)
            {
                if (node.SplitType == SplitType.Horizontal)
                {
                    split_horizontal(node, bestFit.Width, bestFit.Height, freeList);
                }
                else
                {
                    split_vertical(node, bestFit.Width, bestFit.Height, freeList);
                }
                node.Texture = bestFit;
                node.Bounds.Width = bestFit.Width;
                node.Bounds.Height = bestFit.Height;
                textures.Remove(bestFit);
            }
            _Atlas.Nodes.Add(node);
        }
        return textures;
    }

    private MagickImage create_atlas_image(Atlas _Atlas)
    {
        MagickImage atlas = new(MagickColors.Transparent, (uint)_Atlas.Width, (uint)_Atlas.Height);

        foreach (Node n in _Atlas.Nodes)
        {
            if (n.Texture != null)
            {
                using (MagickImage src = new(n.Texture.Source))
                {
                    atlas.Composite(src, n.Bounds.X, n.Bounds.Y, CompositeOperator.Over);
                }
            }
        }

        return atlas;
    }
}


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
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int valueSize);

    public static List<MewMewImportItem> pick(List<MewMewImportItem> items, string title, string description)
    {
        if (items.Count == 0)
            throw new ScriptCancelledException("No importable resources were found.");
        var bg = System.Drawing.Color.FromArgb(30, 30, 30);
        var panel = System.Drawing.Color.FromArgb(37, 37, 38);
        var header = System.Drawing.Color.FromArgb(45, 45, 48);
        var ink = System.Drawing.Color.FromArgb(235, 235, 235);
        var border = System.Drawing.Color.FromArgb(70, 70, 74);
        var selection = System.Drawing.Color.FromArgb(38, 79, 120);
        using (var form = new System.Windows.Forms.Form())
        {
            form.Text = title;
            form.Width = 1080;
            form.Height = 695;
            form.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            form.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;
            form.BackColor = bg;
            form.ForeColor = ink;
            form.MinimizeBox = false;
            form.HandleCreated += (_, _) =>
            {
                try
                {
                    if (Environment.OSVersion.Platform == PlatformID.Win32NT)
                    {
                        int dark = 1;
                        DwmSetWindowAttribute(form.Handle, 20, ref dark, sizeof(int));
                    }
                }
                catch { }
            };
            var heading = new System.Windows.Forms.Label();
            heading.Dock = System.Windows.Forms.DockStyle.Top;
            heading.Height = 42;
            heading.Padding = new System.Windows.Forms.Padding(10, 9, 8, 0);
            heading.Text = description;
            form.Controls.Add(heading);

            var buttons = new System.Windows.Forms.FlowLayoutPanel();
            buttons.Dock = System.Windows.Forms.DockStyle.Bottom;
            buttons.Height = 46;
            buttons.Padding = new System.Windows.Forms.Padding(6);
            buttons.WrapContents = false;
            buttons.FlowDirection = System.Windows.Forms.FlowDirection.RightToLeft;
            var accept = new System.Windows.Forms.Button() { Text = "Continue", Width = 96, Height = 28 };
            var cancel = new System.Windows.Forms.Button() { Text = "Cancel", Width = 86, Height = 28 };
            var none = new System.Windows.Forms.Button() { Text = "Select none", Width = 90, Height = 28 };
            var all = new System.Windows.Forms.Button() { Text = "Select all", Width = 90, Height = 28 };
            foreach (var b in new[] { accept, cancel, none, all })
            {
                b.FlatStyle = System.Windows.Forms.FlatStyle.Flat;
                b.FlatAppearance.BorderColor = border;
                b.BackColor = panel;
                b.ForeColor = ink;
                buttons.Controls.Add(b);
            }
            form.Controls.Add(buttons);
            var preview = new System.Windows.Forms.TextBox();
            preview.Dock = System.Windows.Forms.DockStyle.Bottom;
            preview.Height = 170;
            preview.Multiline = true;
            preview.ReadOnly = true;
            preview.ScrollBars = System.Windows.Forms.ScrollBars.Both;
            preview.WordWrap = false;
            preview.BackColor = panel;
            preview.ForeColor = ink;
            preview.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            preview.Font = new System.Drawing.Font("Consolas", 9f);
            form.Controls.Add(preview);
            var grid = new System.Windows.Forms.DataGridView();
            grid.Dock = System.Windows.Forms.DockStyle.Fill;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.AutoGenerateColumns = false;
            grid.SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            grid.EditMode = System.Windows.Forms.DataGridViewEditMode.EditOnEnter;
            grid.BackgroundColor = bg;
            grid.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            grid.GridColor = border;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersDefaultCellStyle.BackColor = header;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = ink;
            grid.DefaultCellStyle.BackColor = panel;
            grid.DefaultCellStyle.ForeColor = ink;
            grid.DefaultCellStyle.SelectionBackColor = selection;
            grid.DefaultCellStyle.SelectionForeColor = System.Drawing.Color.White;
            grid.AlternatingRowsDefaultCellStyle.BackColor = System.Drawing.Color.FromArgb(33, 33, 34);
            grid.AlternatingRowsDefaultCellStyle.ForeColor = ink;
            grid.AlternatingRowsDefaultCellStyle.SelectionBackColor = selection;
            grid.AlternatingRowsDefaultCellStyle.SelectionForeColor = System.Drawing.Color.White;
            grid.RowTemplate.Height = 32;
            grid.Columns.Add(new System.Windows.Forms.DataGridViewCheckBoxColumn() { HeaderText = "Import", Width = 58, FlatStyle = System.Windows.Forms.FlatStyle.Flat, SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new System.Windows.Forms.DataGridViewTextBoxColumn() { HeaderText = "Asset", Width = 240, ReadOnly = true, SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new System.Windows.Forms.DataGridViewTextBoxColumn() { HeaderText = "Type", Width = 85, ReadOnly = true, SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new System.Windows.Forms.DataGridViewTextBoxColumn() { HeaderText = "Action", Width = 95, ReadOnly = true, SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new System.Windows.Forms.DataGridViewTextBoxColumn() { HeaderText = "Details", Width = 195, ReadOnly = true, SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable });
            grid.Columns.Add(new System.Windows.Forms.DataGridViewTextBoxColumn() { HeaderText = "Source", AutoSizeMode = System.Windows.Forms.DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 160, ReadOnly = true, SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable });
            foreach (MewMewImportItem item in items)
            {
                int id = grid.Rows.Add(true, item.Name, item.Kind, item.Action, item.Details, item.Source);
                grid.Rows[id].Tag = item;
            }
            form.Controls.Add(grid);
            grid.BringToFront();
            grid.SelectionChanged += (_, _) =>
            {
                if (grid.CurrentRow?.Tag is MewMewImportItem item)
                {
                    try { preview.Text = item.Preview == null ? item.Details : item.Preview(); }
                    catch (Exception ex) { preview.Text = ex.Message; }
                }
            };
            all.Click += (_, _) => { foreach (System.Windows.Forms.DataGridViewRow row in grid.Rows) row.Cells[0].Value = true; };
            none.Click += (_, _) => { foreach (System.Windows.Forms.DataGridViewRow row in grid.Rows) row.Cells[0].Value = false; };
            bool confirmed = false;
            accept.Click += (_, _) => { grid.EndEdit(); confirmed = true; form.Close(); };
            cancel.Click += (_, _) => form.Close();
            grid.ClearSelection();
            grid.CurrentCell = null;
            form.ShowDialog();
            if (!confirmed)
                throw new ScriptCancelledException("Import cancelled.");
            var result = new List<MewMewImportItem>();
            foreach (System.Windows.Forms.DataGridViewRow row in grid.Rows)
                if (row.Cells[0].Value is bool include && include && row.Tag is MewMewImportItem item)
                    result.Add(item);
            if (result.Count == 0)
                throw new ScriptCancelledException("No resources were selected.");
            return result;
        }
    }
}
