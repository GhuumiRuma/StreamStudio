using StreamStudio.Core.Common;

namespace StreamStudio.Core.Tests.Common;

public sealed class UniqueNamesTests
{
    [Fact]
    public void A_free_name_is_kept_as_it_is()
    {
        Assert.Equal("Camera", UniqueNames.Find("Camera", _ => false, number => UniqueNames.Spaced("Camera", number)));
    }

    [Fact]
    public void A_taken_name_gets_the_first_free_number_from_two()
    {
        var taken = new HashSet<string>(["Camera", "Camera 2", "Camera 4"], StringComparer.Ordinal);

        Assert.Equal("Camera 3", UniqueNames.Find("Camera", taken.Contains, number => UniqueNames.Spaced("Camera", number)));
    }

    [Fact]
    public void Numbers_can_run_out_only_when_the_caller_says_where_they_stop()
    {
        var taken = new HashSet<string>(["Cam", "Cam (2)", "Cam (3)"], StringComparer.OrdinalIgnoreCase);

        Assert.Null(UniqueNames.Find("cam", taken.Contains, number => UniqueNames.Bracketed("cam", number), below: 4));
        Assert.Equal("cam (4)", UniqueNames.Find("cam", taken.Contains, number => UniqueNames.Bracketed("cam", number)));
    }
}