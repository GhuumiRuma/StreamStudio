using StreamStudio.Core.Studio;

namespace StreamStudio.Core.Tests.Studio;

public sealed class SoundGroupDeletionTests
{
    [Fact]
    public void Deleting_a_populated_group_keeps_sound_colours_and_undo_restores_its_position_and_memberships()
    {
        var state = StateWithPopulatedGroup();

        var undo = StudioActions.DeleteSoundGroup(state, "board", "deleted");

        Assert.NotNull(undo);
        Assert.Equal(["first", "last"], state.Soundboards[0].Groups.Select(g => g.Id));
        Assert.Equal(
            [("s1", (string?)null, "#E11D48"), ("s2", (string?)null, "#2563EB")],
            state.Soundboards[0].Sounds.Select(s => (s.Id, s.GroupId, s.Color)));

        undo(state);

        Assert.Equal(["first", "deleted", "last"], state.Soundboards[0].Groups.Select(g => g.Id));
        Assert.Equal(("Deleted", "#7C3AED"), (state.Soundboards[0].Groups[1].Name, state.Soundboards[0].Groups[1].Color));
        Assert.Equal(
            [("s1", (string?)"deleted", "#E11D48"), ("s2", (string?)"deleted", "#2563EB")],
            state.Soundboards[0].Sounds.Select(s => (s.Id, s.GroupId, s.Color)));
    }

    [Fact]
    public void Undo_does_not_overwrite_a_sound_reassigned_after_group_deletion()
    {
        var state = StateWithPopulatedGroup();
        var undo = StudioActions.DeleteSoundGroup(state, "board", "deleted");
        Assert.NotNull(undo);

        state.Soundboards[0].Sounds.Single(s => s.Id == "s1").GroupId = "last";
        undo(state);

        Assert.Equal("last", state.Soundboards[0].Sounds.Single(s => s.Id == "s1").GroupId);
        Assert.Equal("deleted", state.Soundboards[0].Sounds.Single(s => s.Id == "s2").GroupId);
    }

    private static StudioState StateWithPopulatedGroup() => new()
    {
        Soundboards =
        {
            new Soundboard
            {
                Id = "board",
                Groups =
                {
                    new SoundGroup { Id = "first", Name = "First", Color = "#22C55E" },
                    new SoundGroup { Id = "deleted", Name = "Deleted", Color = "#7C3AED" },
                    new SoundGroup { Id = "last", Name = "Last", Color = "#F59E0B" },
                },
                Sounds =
                {
                    new SoundItem { Id = "s1", GroupId = "deleted", Color = "#E11D48" },
                    new SoundItem { Id = "s2", GroupId = "deleted", Color = "#2563EB" },
                },
            },
        },
    };
}
