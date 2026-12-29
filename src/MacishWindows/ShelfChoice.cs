using System.Collections.Generic;
using System.Linq;

namespace MacishWindows;

/// <summary>A group of apps in Settings, or a folder that could become one.</summary>
public sealed record ShelfChoice(string Folder, string Name, int Count)
{
    public string Detail => Count == 1 ? "1 item" : $"{Count} items";
}

/// <summary>A shortcut on the desktop, and which group shows it.</summary>
/// <param name="Groups">Only here so the row is redrawn when the groups change.</param>
/// <param name="Current">The folder of its group, or null for none.</param>
public sealed record LooseShortcut(AppSettings Settings, ShelfItem Item, string Groups, string? Current)
{
    public List<LooseOption> Options =>
        Settings.Shelves.Select(shelf => new LooseOption(this, shelf.Name, shelf.Folder)).Prepend(new LooseOption(this, "None", null)).ToList();
}

/// <summary>One of the groups a shortcut could be in.</summary>
public sealed record LooseOption(LooseShortcut Shortcut, string Name, string? Folder)
{
    public string FullName => $"{Shortcut.Item.Name}: {Name}";

    public bool IsChosen
    {
        get => Folder == Shortcut.Current;
        set
        {
            if (value && !IsChosen)
                Shortcut.Settings.PutShortcut(Shortcut.Item.FilePath, Folder);
        }
    }
}
