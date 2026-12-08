using CSharpFar.Core.Models;

namespace CSharpFar.App.UserMenu;

internal static class UserMenuItemRules
{
    public static string EffectiveCommand(UserMenuItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return string.IsNullOrWhiteSpace(item.Command)
            ? item.Title
            : item.Command;
    }

    public static string DisplayText(UserMenuItem item)
    {
        string command = EffectiveCommand(item);
        if (command.IndexOfAny('\r', '\n') >= 0)
        {
            int lines = command.Replace("\r\n", "\n").Replace('\r', '\n').Count(c => c == '\n') + 1;
            return $"{item.Title}  →  [{item.Shell ?? "Automatic"}, {lines} lines]";
        }
        if (item.Shell is not null)
            return $"{item.Title}  →  [{item.Shell}] {command}";
        return string.Equals(item.Title, command, StringComparison.Ordinal)
            ? item.Title
            : item.Title + "  →  " + command;
    }

    public static string? NormalizeCommand(string title, string? command)
    {
        ArgumentNullException.ThrowIfNull(title);
        return string.IsNullOrWhiteSpace(command) ||
               string.Equals(title, command, StringComparison.Ordinal)
            ? null
            : command;
    }

    public static UserMenuItem Clone(UserMenuItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new UserMenuItem
        {
            Title = item.Title,
            Command = item.Command,
            Platform = item.Platform,
            Shell = item.Shell,
        };
    }

    public static UserMenuItem[] CloneItems(IEnumerable<UserMenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(Clone).ToArray();
    }

    public static UserMenuItem[] NormalizeItems(IEnumerable<UserMenuItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(item => new UserMenuItem
        {
            Title = item.Title,
            Command = NormalizeCommand(item.Title, item.Command),
            Platform = item.Platform,
            Shell = item.Shell,
        }).ToArray();
    }
    public static string? FindValidationError(IReadOnlyList<UserMenuItem> items)
    {
        foreach (UserMenuItem item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Title))
                return "Every menu item must have a non-empty title.";
            if (item.Platform is { } platform && !Enum.IsDefined(platform))
                return "Unsupported menu platform: " + platform;
        }
        return null;
    }
}
