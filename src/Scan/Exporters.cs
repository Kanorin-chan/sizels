using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml;
using SizeLS.Model;
using SizeLS.Util;

namespace SizeLS.Scan;

public static class Exporters
{
    static readonly string[] Header =
    {
        "Name", "Path", "Type", "SizeBytes", "Size", "PercentOfParent", "PercentOfTotal",
        "Files", "Folders", "Created", "Modified", "Accessed", "Attributes", "Owner"
    };

    public static void Csv(string file, IEnumerable<FsNode> rows, long total)
    {
        using var w = new StreamWriter(file, false, new UTF8Encoding(true));
        w.WriteLine(string.Join(",", Header));
        foreach (var n in rows)
        {
            w.WriteLine(string.Join(",",
                Csv(n.Name), Csv(n.FullPath), Csv(n.IsDirectory ? "folder" : "file"),
                Format.Raw(n.Size), Csv(Format.Size(n.Size)),
                n.PercentOfParent.ToString("0.##", CultureInfo.InvariantCulture),
                (total > 0 ? n.Size * 100d / total : 0).ToString("0.##", CultureInfo.InvariantCulture),
                n.IsDirectory ? n.FileCount.ToString(CultureInfo.InvariantCulture) : "",
                n.IsDirectory ? n.DirCount.ToString(CultureInfo.InvariantCulture) : "",
                Csv(Format.Time(n.Created)), Csv(Format.Time(n.Modified)),
                Csv(Format.Time(n.Accessed)), Csv(n.Attr.ToString()), Csv(n.Owner)));
        }
    }

    static string Csv(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        bool needs = s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r');
        s = s.Replace("\"", "\"\"");
        return needs ? $"\"{s}\"" : s;
    }

    public static void Xml(string file, FsNode root)
    {
        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(true) };
        using var x = XmlWriter.Create(file, settings);
        x.WriteStartDocument();
        x.WriteStartElement("scan");
        x.WriteAttributeString("generated", DateTime.Now.ToString("s"));
        WriteNode(x, root);
        x.WriteEndElement();
        x.WriteEndDocument();
    }

    static void WriteNode(XmlWriter x, FsNode n)
    {
        x.WriteStartElement(n.IsDirectory ? "folder" : "file");
        x.WriteAttributeString("name", n.Name);
        x.WriteAttributeString("size", Format.Raw(n.Size));
        if (n.IsDirectory)
        {
            x.WriteAttributeString("files", n.FileCount.ToString(CultureInfo.InvariantCulture));
            x.WriteAttributeString("folders", n.DirCount.ToString(CultureInfo.InvariantCulture));
        }
        x.WriteAttributeString("created", Format.Time(n.Created));
        x.WriteAttributeString("modified", Format.Time(n.Modified));
        if (n.Children is not null)
            foreach (var c in n.Children) WriteNode(x, c);
        x.WriteEndElement();
    }

    public static void Json(string file, IEnumerable<FsNode> rows, long total)
    {
        using var fs = File.Create(file);
        Json(fs, rows, total);
    }

    /// <summary>Writes to any stream, so -json can go straight to stdout.</summary>
    public static void Json(Stream stream, IEnumerable<FsNode> rows, long total)
    {
        using var w = new Utf8JsonWriter(stream);
        w.WriteStartObject();
        w.WriteString("generated", DateTime.Now.ToString("s"));
        w.WriteNumber("total", total);
        w.WriteStartArray("items");
        foreach (var n in rows)
        {
            w.WriteStartObject();
            w.WriteString("name", n.Name);
            w.WriteString("path", n.FullPath);
            w.WriteString("type", n.IsDirectory ? "folder" : "file");
            w.WriteNumber("size", n.Size);
            w.WriteNumber("percentOfParent", n.PercentOfParent);
            w.WriteNumber("percentOfTotal", total > 0 ? Math.Round(n.Size * 100d / total, 4) : 0);
            if (n.IsDirectory)
            {
                w.WriteNumber("files", n.FileCount);
                w.WriteNumber("folders", n.DirCount);
            }
            w.WriteString("created", Format.Time(n.Created));
            w.WriteString("modified", Format.Time(n.Modified));
            w.WriteString("accessed", Format.Time(n.Accessed));
            w.WriteString("attributes", n.Attr.ToString());
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    /// <summary>Picks the writer from the extension, like the original's -exp list.</summary>
    public static void ByExtension(string file, FsNode root, IEnumerable<FsNode> rows, long total)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        switch (ext)
        {
            case ".xml": Xml(file, root); break;
            case ".json": Json(file, rows, total); break;
            default: Csv(file, rows, total); break;
        }
    }
}
