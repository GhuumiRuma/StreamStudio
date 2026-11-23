using System.Numerics;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

public sealed class SkinColourTests
{
    private const int PictureWidth = 480;
    private const int PictureHeight = 560;

    private static readonly (byte R, byte G, byte B) SkinTone = (214, 164, 134);
    private static readonly (byte R, byte G, byte B) Hair = (35, 25, 20);
    private static readonly (byte R, byte G, byte B) Wall = (20, 60, 220);

    // The average face in a picture, with its skin mask drawn.
    private sealed class Shot
    {
        public Shot(float x = 240f, float y = 230f, float roll = 0f, MaskPlanes needs = MaskPlanes.Skin, int width = PictureWidth, int height = PictureHeight)
        {
            var points = new float[FaceLandmarkLayout.Length];
            MeanFace.Place(x, y, 200f, roll, points);
            Masks = new FaceMasks();
            Assert.True(Masks.Build(points, FaceCell.Around(points), needs, FaceShape.From(new FaceLook())));
            Picture = new TapImage(PictureWidth, PictureHeight);
            Picture.Begin(width, height);
        }

        public FaceMasks Masks { get; }

        public TapImage Picture { get; }

        public bool OnSkin(int x, int y) => Masks.Sample(MaskPlanes.Skin, x + 0.5f, y + 0.5f) >= 0.5f;

        public void Paint(Func<int, int, (byte R, byte G, byte B)> colourAt)
        {
            var pixels = Picture.Pixels;
            for (var y = 0; y < Picture.Height; y++)
            {
                for (var x = 0; x < Picture.Width; x++)
                {
                    var (r, g, b) = colourAt(x, y);
                    var at = (y * Picture.Width + x) * 4;
                    pixels[at] = r;
                    pixels[at + 1] = g;
                    pixels[at + 2] = b;
                    pixels[at + 3] = 255;
                }
            }
        }
    }

    private static Vector3 Unit((byte R, byte G, byte B) tone) => new Vector3(tone.R, tone.G, tone.B) / 255f;

    [Fact]
    public void A_flat_colour_is_read_back_with_how_bright_it_looks()
    {
        var shot = new Shot();
        shot.Paint((_, _) => SkinTone);

        Assert.True(SkinColour.Estimate(shot.Masks, shot.Picture, out var colour, out var luma));
        var expected = Unit(SkinTone);
        Assert.Equal(expected.X, colour.X, 0.003f);
        Assert.Equal(expected.Y, colour.Y, 0.003f);
        Assert.Equal(expected.Z, colour.Z, 0.003f);
        Assert.Equal(0.2126f * colour.X + 0.7152f * colour.Y + 0.0722f * colour.Z, luma, 0.0001f);
        Assert.InRange(luma, 0.6f, 0.7f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.5f)]
    [InlineData(-0.8f)]
    public void Only_the_skin_is_read_however_the_head_is_tilted(float roll)
    {
        var shot = new Shot(roll: roll);
        shot.Paint((x, y) => shot.OnSkin(x, y) ? SkinTone : Wall);

        var spots = new Vector3[SkinColour.MostSpots];
        var count = SkinColour.Gather(shot.Masks, shot.Picture, spots);

        Assert.InRange(count, 300, SkinColour.MostSpots);
        var skin = Unit(SkinTone);
        var strays = spots.Take(count).Count(spot => Vector3.Distance(spot, skin) > 0.01f);
        Assert.Equal(0, strays);

        Assert.True(SkinColour.Estimate(shot.Masks, shot.Picture, out var colour, out _));
        Assert.Equal(0f, Vector3.Distance(colour, skin), 0.005f);
    }

    [Fact]
    public void A_stretch_of_hair_across_the_forehead_does_not_pull_the_colour_off()
    {
        var shot = new Shot();
        shot.Paint((x, y) => y < 210 ? Hair : SkinTone);

        var spots = new Vector3[SkinColour.MostSpots];
        var count = SkinColour.Gather(shot.Masks, shot.Picture, spots);
        var plainMean = spots.Take(count).Aggregate(Vector3.Zero, (sum, spot) => sum + spot) / count;
        var skin = Unit(SkinTone);
        Assert.True(Vector3.Distance(plainMean, skin) > 0.1f, "the hair is meant to be enough to spoil a plain average");

        Assert.True(SkinColour.Estimate(shot.Masks, shot.Picture, out var colour, out _));
        Assert.Equal(0f, Vector3.Distance(colour, skin), 0.005f);
    }

    [Fact]
    public void Nothing_is_read_when_the_skin_is_not_in_the_picture_or_was_not_drawn()
    {
        var spots = new Vector3[SkinColour.MostSpots];

        var away = new Shot(x: -600f);
        away.Paint((_, _) => SkinTone);
        Assert.Equal(0, SkinColour.Gather(away.Masks, away.Picture, spots));
        Assert.False(SkinColour.Estimate(away.Masks, away.Picture, out var colour, out var luma));
        Assert.Equal((Vector3.Zero, 0f), (colour, luma));

        var lipsOnly = new Shot(needs: MaskPlanes.Lips);
        lipsOnly.Paint((_, _) => SkinTone);
        Assert.Equal(0, SkinColour.Gather(lipsOnly.Masks, lipsOnly.Picture, spots));
        Assert.False(SkinColour.Estimate(lipsOnly.Masks, lipsOnly.Picture, out _, out _));
    }

    [Fact]
    public void Too_small_a_corner_of_the_face_is_not_enough_to_go_on()
    {
        var corner = new Shot(x: 3f, y: 3f, width: 6, height: 6);
        corner.Paint((_, _) => SkinTone);

        var spots = new Vector3[SkinColour.MostSpots];
        Assert.InRange(SkinColour.Gather(corner.Masks, corner.Picture, spots), 0, SkinColour.FewestSpots - 1);
        Assert.False(SkinColour.Estimate(corner.Masks, corner.Picture, out _, out _));
    }

    [Fact]
    public void There_has_to_be_room_for_every_spot()
    {
        var shot = new Shot();
        Assert.Throws<ArgumentException>(() => SkinColour.Gather(shot.Masks, shot.Picture, new Vector3[SkinColour.MostSpots - 1]));
    }
}
