namespace StreamStudio.Core.Presentation.Studio;

/// <summary>The sentences the headphones picker shows.</summary>
public static class HeadphonesWords
{
    public const string NotFound = "Couldn't find your headphones. ";
    public const string PlaysThroughWindowsDefault = "Listening in now plays through whatever Windows uses for sound.";

    public static string CouldntSwitch(string name) => $"Couldn't switch to {name}. ";

    public static string PlaysThrough(string name) => $"Listening in now plays through {name}.";
}
