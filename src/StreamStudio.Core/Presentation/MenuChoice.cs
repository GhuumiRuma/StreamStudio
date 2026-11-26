namespace StreamStudio.Core.Presentation;

/// <summary>A line in a pop-up menu. <see cref="Checked"/> is null for plain actions.</summary>
public sealed record MenuChoice(string Key, string Label, string? Shortcut = null, bool Enabled = true, bool? Checked = null, string? AccessibleName = null);
