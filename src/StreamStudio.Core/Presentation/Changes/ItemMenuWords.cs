namespace StreamStudio.Core.Presentation.Changes;

/// <summary>The words and shortcuts for the menu every list item shares.</summary>
public static class ItemMenuWords
{
    public const string Rename = "Rename";
    public const string Duplicate = "Duplicate";
    public const string Delete = "Delete";
    public const string MoveUp = "Move up";
    public const string MoveDown = "Move down";

    public const string RenameKey = "F2";
    public const string DuplicateKey = "Ctrl+D";
    public const string DeleteKey = "Del";
    public const string MoveUpKey = "Alt+↑";
    public const string MoveDownKey = "Alt+↓";

    /// <summary>What a screen reader calls the button that opens the menu.</summary>
    public static string ButtonLabel(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "More actions" : $"More actions for {name}";
}
