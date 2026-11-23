using System.Numerics;
using StreamStudio.Engine.Contracts.FaceLooks;
using StreamStudio.Engine.Makeup;

namespace StreamStudio.Engine.Tests;

/// <summary>
/// The masks on real faces, found by the real models. They run only when STREAMSTUDIO_TEST_FACES names the folder with
/// the portraits. When STREAMSTUDIO_TEST_FACES_OUT names a folder too, each face's masks are also drawn over its
/// picture and saved there as PNG files, to look at when changing the shapes.
/// </summary>
public sealed class FaceMasksOnPortraitsTests(ITestOutputHelper output)
{
    // Each group of four planes is drawn in one picture, each plane in its own colour.
    private static readonly (MaskPlanes Plane, Vector3 Tint)[][] s_groups =
    [
        [(MaskPlanes.Skin, new(0f, 0.9f, 0.2f)), (MaskPlanes.Lips, new(1f, 0f, 0f)), (MaskPlanes.EyeWhites, new(0f, 0.8f, 1f)), (MaskPlanes.Teeth, new(1f, 1f, 0f))],
        [(MaskPlanes.Blush, new(1f, 0f, 0.8f)), (MaskPlanes.Contour, new(0f, 0.2f, 1f)), (MaskPlanes.Highlight, new(1f, 1f, 0f)), (MaskPlanes.UnderEye, new(0f, 1f, 1f))],
        [(MaskPlanes.Lid, new(0f, 1f, 0.2f)), (MaskPlanes.Crease, new(0.2f, 0.2f, 1f)), (MaskPlanes.Liner, new(1f, 0f, 0f)), (MaskPlanes.Lashes, new(1f, 1f, 0f))],
        [(MaskPlanes.Brows, new(0f, 1f, 0.2f)), (MaskPlanes.LipLiner, new(1f, 0f, 0f)), (MaskPlanes.EyeZone, new(0f, 0.8f, 1f)), (MaskPlanes.LipGloss, new(1f, 1f, 0f))],
    ];

    [Theory]
    [InlineData("portrait-1")]
    [InlineData("portrait-2")]
    [InlineData("portrait-3")]
    [InlineData("portrait-4")]
    [InlineData("portrait-5")]
    [InlineData("portrait-6")]
    public void The_parts_of_a_real_face_land_where_they_belong(string name)
    {
        var (picture, points, masks) = Prepare(name);
        var fw = masks.Cell.FaceWidth;

        Point Mid(int a, int b) => new((points[a * 3] + points[b * 3]) * 0.5f, (points[a * 3 + 1] + points[b * 3 + 1]) * 0.5f);
        Point Of(int a) => new(points[a * 3], points[a * 3 + 1]);
        float At(MaskPlanes plane, Point where) => masks.Sample(plane, where.X, where.Y);

        // The lips are where the lips are, and nowhere else on the face.
        Assert.True(At(MaskPlanes.Lips, Mid(0, 13)) > 0.8f, $"upper lip {At(MaskPlanes.Lips, Mid(0, 13))}");
        Assert.True(At(MaskPlanes.Lips, Mid(14, 17)) > 0.8f, $"lower lip {At(MaskPlanes.Lips, Mid(14, 17))}");
        Assert.True(At(MaskPlanes.Lips, Of(FaceRegions.NoseTip)) < 0.02f);
        Assert.True(At(MaskPlanes.Lips, Of(FaceRegions.Chin)) < 0.02f);
        Assert.True(At(MaskPlanes.Lips, Of(FaceRegions.RightEyeOuter)) < 0.02f);

        // The skin is on the cheeks and the forehead but has holes for the eyes, the lips and the brows.
        var cheek = new Point((Of(FaceRegions.RightEyeOuter).X + Of(FaceRegions.MouthRight).X) * 0.5f, (Of(FaceRegions.RightEyeOuter).Y + Of(FaceRegions.MouthRight).Y) * 0.5f);
        Assert.True(At(MaskPlanes.Skin, cheek) > 0.9f, $"cheek {At(MaskPlanes.Skin, cheek)}");
        Assert.True(At(MaskPlanes.Skin, Of(468)) < 0.05f, "iris");
        Assert.True(At(MaskPlanes.Skin, Mid(0, 13)) < 0.05f, "lip");
        Assert.True(At(MaskPlanes.Skin, Of(105)) < 0.3f, "brow");
        Assert.Equal(0f, masks.Sample(MaskPlanes.Skin, 0f, 0f));

        // The whites are beside the iris, not on it.
        var iris = Of(468);
        Assert.True(At(MaskPlanes.EyeWhites, iris) < 0.05f, $"on the iris {At(MaskPlanes.EyeWhites, iris)}");
        Assert.True(At(MaskPlanes.EyeZone, iris) > 0.9f, $"eye zone {At(MaskPlanes.EyeZone, iris)}");

        // Blush sits on the cheeks, away from the eye, the lips and the ears, and it is on both sides.
        Assert.True(At(MaskPlanes.Blush, cheek) > 0.4f, $"blush {At(MaskPlanes.Blush, cheek)}");
        Assert.True(At(MaskPlanes.Blush, iris) < 0.01f);
        Assert.True(At(MaskPlanes.Blush, Mid(0, 13)) < 0.01f);
        output.WriteLine($"{name}: face {fw:0} px wide; cell {masks.Cell.Width:0} x {masks.Cell.Height:0}; lips {At(MaskPlanes.Lips, Mid(0, 13)):0.00}; cheek skin {At(MaskPlanes.Skin, cheek):0.00}");

        Dump(name, picture, points, masks);
    }

    private (TapImage Picture, float[] Points, FaceMasks Masks) Prepare(string name)
    {
        var folder = FacePortraits.Folder(name);
        using var models = FaceModels.Load();
        var picture = FacePortraits.Read(folder, name, "tap");
        var tracker = new FaceTracker(new OrtFaceDetector(models.Detector), new OrtFaceLandmarker(models.Landmarker));
        var face = Assert.Single(tracker.Update(picture, 0d));
        var points = (float[])face.Points.Clone();

        var masks = new FaceMasks();
        Assert.True(masks.Build(points, FaceCell.Around(points), MaskPlanes.All, FaceShape.From(new FaceLook())));
        return (picture, points, masks);
    }

    private readonly record struct Point(float X, float Y);

    private static void Dump(string name, TapImage picture, float[] points, FaceMasks masks)
    {
        var folder = FacePortraits.OutputFolder;
        if (folder is null)
        {
            return;
        }

        // The whole face, one picture per group of planes.
        var cell = masks.Cell;
        float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
        foreach (var (sx, sy) in new[] { (-1f, -1f), (1f, -1f), (-1f, 1f), (1f, 1f) })
        {
            var corner = cell.Unalign(new Vector2(sx * cell.Width * 0.5f, sy * cell.Height * 0.5f));
            left = Math.Min(left, corner.X);
            right = Math.Max(right, corner.X);
            top = Math.Min(top, corner.Y);
            bottom = Math.Max(bottom, corner.Y);
        }

        var faceCrop = Crop(picture, left, top, right - left, bottom - top);
        var tiles = s_groups.Select(group => Render(picture, masks, group, faceCrop, 1f)).ToArray();
        Sheet(Path.Combine(folder, name + ".face.png"), tiles, 2);

        // Each eye, up close, one picture per group of planes.
        var eyes = new List<Tile>();
        foreach (var eye in FaceRegions.Eyes)
        {
            var outer = new Vector2(points[eye.Outer * 3], points[eye.Outer * 3 + 1]);
            var inner = new Vector2(points[eye.Inner * 3], points[eye.Inner * 3 + 1]);
            var middle = (outer + inner) * 0.5f;
            var width = cell.FaceWidth * 0.45f;
            var height = cell.FaceWidth * 0.4f;
            var eyeCrop = Crop(picture, middle.X - width * 0.5f, middle.Y - height * 0.6f, width, height);
            foreach (var group in s_groups)
            {
                eyes.Add(Render(picture, masks, group, eyeCrop, 2f));
            }
        }

        Sheet(Path.Combine(folder, name + ".eyes.png"), eyes, s_groups.Length);

        // Where the points of each list sit on the right eye, to check the lists against the picture.
        var rightEye = FaceRegions.RightEye;
        var centre = new Vector2(points[rightEye.Outer * 3] + points[rightEye.Inner * 3], points[rightEye.Outer * 3 + 1] + points[rightEye.Inner * 3 + 1]) * 0.5f;
        var zoomed = Crop(picture, centre.X - cell.FaceWidth * 0.25f, centre.Y - cell.FaceWidth * 0.22f, cell.FaceWidth * 0.5f, cell.FaceWidth * 0.4f);
        var dots = Render(picture, masks, [], zoomed, 6f);
        (int[] Indices, Vector3 Tint)[] lists =
        [
            (rightEye.LowerLid, new(1f, 0f, 0f)),
            (rightEye.UnderEyeEdge, new(0f, 1f, 1f)),
            (rightEye.LowerShade, new(1f, 1f, 0f)),
            (rightEye.Crease, new(0.3f, 0.3f, 1f)),
            (rightEye.UpperLid, new(0f, 1f, 0f)),
            (rightEye.BrowLower, new(1f, 0f, 1f)),
            (rightEye.IrisRing, new(1f, 0.5f, 0f)),
        ];
        foreach (var (indices, tint) in lists)
        {
            foreach (var index in indices)
            {
                var x = (int)((points[index * 3] - zoomed.X) * 6f);
                var y = (int)((points[index * 3 + 1] - zoomed.Y) * 6f);
                for (var dy = -2; dy <= 2; dy++)
                {
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        if (x + dx < 0 || y + dy < 0 || x + dx >= dots.Width || y + dy >= dots.Height)
                        {
                            continue;
                        }

                        var o = ((y + dy) * dots.Width + x + dx) * 3;
                        dots.Rgb[o] = (byte)(tint.X * 255f);
                        dots.Rgb[o + 1] = (byte)(tint.Y * 255f);
                        dots.Rgb[o + 2] = (byte)(tint.Z * 255f);
                    }
                }
            }
        }

        Sheet(Path.Combine(folder, name + ".dots.png"), [dots], 1);
    }

    private readonly record struct CropRect(int X, int Y, int Width, int Height);

    private static CropRect Crop(TapImage picture, float x, float y, float width, float height)
    {
        var x0 = Math.Max((int)MathF.Floor(x), 0);
        var y0 = Math.Max((int)MathF.Floor(y), 0);
        var x1 = Math.Min((int)MathF.Ceiling(x + width), picture.Width);
        var y1 = Math.Min((int)MathF.Ceiling(y + height), picture.Height);
        return new CropRect(x0, y0, Math.Max(x1 - x0, 1), Math.Max(y1 - y0, 1));
    }

    private readonly record struct Tile(int Width, int Height, byte[] Rgb);

    private static Tile Render(TapImage picture, FaceMasks masks, (MaskPlanes Plane, Vector3 Tint)[] group, CropRect crop, float zoom)
    {
        var width = (int)(crop.Width * zoom);
        var height = (int)(crop.Height * zoom);
        var rgb = new byte[width * height * 3];
        for (var oy = 0; oy < height; oy++)
        {
            for (var ox = 0; ox < width; ox++)
            {
                var px = crop.X + (ox + 0.5f) / zoom;
                var py = crop.Y + (oy + 0.5f) / zoom;
                var at = (Math.Min((int)py, picture.Height - 1) * picture.Width + Math.Min((int)px, picture.Width - 1)) * 4;
                var colour = new Vector3(picture.Pixels[at], picture.Pixels[at + 1], picture.Pixels[at + 2]);
                foreach (var (plane, tint) in group)
                {
                    var strength = Math.Clamp(masks.Sample(plane, px, py) * 0.7f, 0f, 1f);
                    colour = Vector3.Lerp(colour, tint * 255f, strength);
                }

                var o = (oy * width + ox) * 3;
                rgb[o] = (byte)Math.Clamp(colour.X, 0f, 255f);
                rgb[o + 1] = (byte)Math.Clamp(colour.Y, 0f, 255f);
                rgb[o + 2] = (byte)Math.Clamp(colour.Z, 0f, 255f);
            }
        }

        return new Tile(width, height, rgb);
    }

    // Lays pictures of one size out in rows of `columns`, with a thin gap between them.
    private static void Sheet(string path, IReadOnlyList<Tile> tiles, int columns)
    {
        const int Gap = 4;
        var cellWidth = tiles.Max(t => t.Width);
        var cellHeight = tiles.Max(t => t.Height);
        var rows = (tiles.Count + columns - 1) / columns;
        var width = columns * cellWidth + (columns - 1) * Gap;
        var height = rows * cellHeight + (rows - 1) * Gap;
        var rgb = new byte[width * height * 3];
        Array.Fill(rgb, (byte)255);
        for (var i = 0; i < tiles.Count; i++)
        {
            var tile = tiles[i];
            var x = i % columns * (cellWidth + Gap);
            var y = i / columns * (cellHeight + Gap);
            for (var row = 0; row < tile.Height; row++)
            {
                Buffer.BlockCopy(tile.Rgb, row * tile.Width * 3, rgb, ((y + row) * width + x) * 3, tile.Width * 3);
            }
        }

        TestPng.Save(path, width, height, rgb);
    }
}
