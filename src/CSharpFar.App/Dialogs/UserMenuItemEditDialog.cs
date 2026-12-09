using CSharpFar.App.Editor;
using CSharpFar.App.UserMenu;
using CSharpFar.Core.Models;
using CSharpFar.Shell;
using CSharpFar.Ui;

namespace CSharpFar.App.Dialogs;

internal sealed class UserMenuItemEditDialog
{
    private static readonly PlatformKind?[] PlatformValues =
        [null, PlatformKind.Windows, PlatformKind.MacOs, PlatformKind.Linux];

    private readonly DialogService _dialogs;
    private readonly FormFieldFactory _fields;
    private readonly Func<string, string?, string?>? _editText;

    public UserMenuItemEditDialog(DialogService dialogs, FormFieldFactory fields,
        Func<string, string?, string?>? editText = null)
    {
        _dialogs = dialogs ?? throw new ArgumentNullException(nameof(dialogs));
        _fields = fields ?? throw new ArgumentNullException(nameof(fields));
        _editText = editText;
    }

    public UserMenuItem? Show(UserMenuItem? currentItem)
    {
        TextField title = _fields.Text(new TextFieldOptions(currentItem?.Title ?? string.Empty));
        var command = new EditorFormTextModel(currentItem?.Command ?? string.Empty);
        var commandRow = FormControls.MultiLineText(command, height: 6, fullScreenEditor: _editText is not null);
        TextInputRow titleRow = FormControls.Text(title);
        var platformRow = FormControls.Dropdown("Platform", PlatformValues, FormatPlatform, currentItem?.Platform);

        var registry = ShellComposition.CreateRegistry();
        var choices = new List<ShellChoice> { new(null, "Automatic (default)", null) };
        choices.AddRange(registry.Profiles.Select(profile => new ShellChoice(profile.Id, profile.DisplayName, profile)));
        if (currentItem?.Shell is { } saved && !registry.TryGetById(saved, out _))
            choices.Add(new ShellChoice(saved, saved + " (unknown)", null));
        ShellChoice initial = choices.First(choice => string.Equals(choice.Id, currentItem?.Shell, StringComparison.OrdinalIgnoreCase));
        var shellRow = FormControls.Dropdown("Shell", choices, choice =>
            choice.Profile is { } profile && platformRow.Value is { } platform && !profile.Supports(platform)
                ? choice.Label + " (other platform)" : choice.Label, initial);
        var actions = FormControls.OkCancel();

        return _dialogs.Form(
            new FormDialogOptions("User menu item", 72, 26) { ResizeMode = DialogResizeMode.Width },
            rows: () =>
            [
                FormControls.Label("Title"),
                titleRow,
                FormControls.Spacer(),
                platformRow,
                shellRow,
                FormControls.Spacer(),
                FormControls.Label("Command (optional; empty = Title)"),
                commandRow,
                FormControls.Label(_editText is null ? "Ctrl+Enter - OK" : "F4 - Full screen editor; Ctrl+Enter - OK"),
                FormControls.Spacer(),
                FormControls.Label("Available placeholders:"),
                FormControls.Label("{current} {selected} {panelDir} {otherPanelDir}"),
                FormControls.Label("{menuDir} {input:Name} {input:Name=Default}"),
            ],
            footer: () => [actions],
            submit: () => Validate(title, command, commandRow, platformRow.Value, shellRow.Value),
            auxiliary: e =>
            {
                if (e.Command != "edit-script" || _editText is null) return false;
                string? edited = _editText(command.Text, shellRow.Value.Id);
                if (edited is not null) command.ReplaceText(edited);
                return true;
            });
    }

    private static FormSubmitResult<UserMenuItem> Validate(TextField title, EditorFormTextModel command,
        MultiLineTextRow commandRow, PlatformKind? platform, ShellChoice shell)
    {
        if (string.IsNullOrWhiteSpace(title.Text))
            return FormSubmit.Invalid<UserMenuItem>("Title is required.", title);

        string normalizedTitle = title.Text.Trim();
        string effectiveCommand = string.IsNullOrWhiteSpace(command.Text) ? normalizedTitle : command.Text;
        try
        {
            CommandTemplate template = CommandTemplateParser.Parse(effectiveCommand);
            if (shell.Id is null)
                CommandTemplateRenderer.ValidatePlacement(template, platform);
            else if (shell.Profile is not null)
                CommandTemplateRenderer.ValidatePlacement(template, platform, shell.Profile);
        }
        catch (FormatException ex)
        {
            return FormSubmit.Invalid<UserMenuItem>(ex.Message, commandRow);
        }

        return FormSubmit.Success(new UserMenuItem
        {
            Title = normalizedTitle,
            Command = UserMenuItemRules.NormalizeCommand(normalizedTitle, command.Text),
            Platform = platform,
            Shell = shell.Id,
        });
    }

    private static string FormatPlatform(PlatformKind? platform) => platform switch
    {
        null => "All platforms",
        PlatformKind.Windows => "Windows",
        PlatformKind.MacOs => "macOS",
        PlatformKind.Linux => "Linux",
        _ => throw new ArgumentOutOfRangeException(nameof(platform)),
    };

    private sealed record ShellChoice(string? Id, string Label, ShellProfile? Profile);
}
