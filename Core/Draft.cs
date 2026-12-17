using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

/// <summary>A movie in progress, saved as XML so it survives closing the app.</summary>
public sealed class Draft
{
    public string Movie = "";
    public Guid Id = Guid.NewGuid();
    /// <summary>The last rip folder opened, or null.</summary>
    public string LastFolder;
    public List<Clip> Clips = new List<Clip>();

    public XElement ToXml()
    {
        return new XElement("draft", new XAttribute("movie", Movie), new XAttribute("id", Id),
            new XAttribute("lastFolder", LastFolder ?? ""),
            Clips.OrderBy(clip => clip.LoadOrder).Select(clip => new XElement("clip",
                new XAttribute("path", clip.Path),
                new XAttribute("source", clip.Source ?? ""),
                new XAttribute("ticks", clip.Duration.Ticks),
                new XAttribute("category", clip.Category ?? ""),
                new XAttribute("skipped", clip.Skipped),
                new XAttribute("name", clip.Name ?? ""))));
    }

    /// <summary>Reads a draft. Throws InvalidDataException when a clip is not valid.</summary>
    public static Draft FromXml(XElement draft)
    {
        var clips = draft.Elements("clip").Select(entry => {
            string path = (string)entry.Attribute("path");
            string category = (string)entry.Attribute("category");
            bool legacySkip = category == "Skip";
            if (legacySkip) category = "extras";
            if (string.IsNullOrEmpty(Path.GetDirectoryName(path)) || !Path.IsPathRooted(path) ||
                category == null || !Clip.Categories.Contains(category))
                throw new InvalidDataException("The saved draft contains an invalid clip.");
            return new Clip {
                Path = path,
                Source = (string)entry.Attribute("source"),
                Duration = TimeSpan.FromTicks((long)entry.Attribute("ticks")),
                Category = category,
                Skipped = legacySkip || ((bool?)entry.Attribute("skipped") ?? false),
                Name = (string)entry.Attribute("name") ?? ""
            };
        }).ToList();
        Guid id;
        return new Draft {
            Movie = (string)draft.Attribute("movie") ?? "",
            Id = Guid.TryParse((string)draft.Attribute("id"), out id) ? id : Guid.NewGuid(),
            LastFolder = (string)draft.Attribute("lastFolder"),
            Clips = clips
        };
    }

    /// <summary>Replaces the file in one step, so a crash mid-save leaves the previous draft intact.</summary>
    public static void Write(string path, XElement draft)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            draft.Save(temporary);
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }
}
