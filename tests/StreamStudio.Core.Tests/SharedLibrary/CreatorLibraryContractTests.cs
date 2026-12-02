using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StreamStudio.Core.SharedLibrary;

namespace StreamStudio.Core.Tests.SharedLibrary;

public sealed class CreatorLibraryContractTests
{
    private const string FixtureHash = "f723f3d3433e75b50e8b17ecb0b917abe49bdb99bb234e38751098cba95df0c7";

    [Fact]
    public void ActualReelForgeFixtureRoundTripsWithItsClosedDependencySet()
    {
        var json = ReadFixture();
        Assert.Equal(FixtureHash, Convert.ToHexStringLower(SHA256.HashData(json)));

        Assert.True(
            CreatorLibraryJson.TryReadProjectRevision(json, out var revision, out var problems),
            Problems(problems));
        Assert.NotNull(revision);
        Assert.Equal("p_fixture_slice0", revision.ProjectId);
        Assert.Equal(
            ["m_fixture_artwork", "m_fixture_broll", "m_fixture_intro", "m_fixture_music"],
            revision.Dependencies.Keys.Order(StringComparer.Ordinal));
        Assert.All(revision.Dependencies.Values, reference => Assert.Equal(1, reference.AssetVersion));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse(json),
            JsonNode.Parse(CreatorLibraryJson.SerializeProjectRevision(revision))));
    }

    [Fact]
    public void UnknownDocumentFieldsSurviveButDoNotMakeTheEnvelopeLossless()
    {
        var node = ParseFixture();
        node["document"]!["futureTimelineHint"] = new JsonObject
        {
            ["capability"] = "sample",
        };
        node["document"]!["main"]![0]!["futureVisualField"] = true;

        Assert.True(
            CreatorLibraryJson.TryReadProjectRevision(
                JsonSerializer.SerializeToUtf8Bytes(node),
                out var revision,
                out var problems),
            Problems(problems));
        Assert.NotNull(revision);
        var again = JsonNode.Parse(CreatorLibraryJson.SerializeProjectRevision(revision))!;
        Assert.Equal("sample", again["document"]!["futureTimelineHint"]!["capability"]!.GetValue<string>());
        Assert.True(again["document"]!["main"]![0]!["futureVisualField"]!.GetValue<bool>());
    }

    [Fact]
    public void ANewerEnvelopeIsNotReadOrWrittenAsTheCurrentVersion()
    {
        var node = ParseFixture();
        node["formatVersion"] = CreatorLibraryJson.FormatVersion + 1;

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem is
        {
            Problem: CreatorLibraryProblem.UnsupportedVersion,
            Path: "$.formatVersion",
        });
    }

    [Fact]
    public void ANewerEditorProjectIsRejectedFromEditing()
    {
        var node = ParseFixture();
        node["editor"]!["projectVersion"] = CreatorLibraryJson.ReelForgeProjectVersion + 1;
        node["document"]!["version"] = CreatorLibraryJson.ReelForgeProjectVersion + 1;

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem.Problem == CreatorLibraryProblem.UnsupportedDocument);
    }

    [Fact]
    public void UnexpectedEnvelopeMembersAreRejected()
    {
        var node = ParseFixture();
        node["cloudToken"] = "not-portable";

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem is
        {
            Problem: CreatorLibraryProblem.UnexpectedMember,
            Path: "$.cloudToken",
        });
    }

    [Fact]
    public void DependencyMapMustExactlyMatchTheDocumentMedia()
    {
        var missing = ParseFixture();
        missing["dependencies"]!.AsObject().Remove("m_fixture_music");
        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(missing),
            out _,
            out var missingProblems));
        Assert.Contains(missingProblems, problem => problem.Problem == CreatorLibraryProblem.MissingDependency);

        var extra = ParseFixture();
        extra["dependencies"]!["m_unused"] = new JsonObject
        {
            ["assetId"] = "asset_unused",
            ["assetVersion"] = 1,
        };
        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(extra),
            out _,
            out var extraProblems));
        Assert.Contains(extraProblems, problem => problem.Problem == CreatorLibraryProblem.UnreferencedDependency);
    }

    [Fact]
    public void DeviceSpecificDocumentDataIsNotPortable()
    {
        var node = ParseFixture();
        node["document"]!["sourcePath"] = @"C:\private\stream.mp4";

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem.Problem == CreatorLibraryProblem.DeviceSpecificData);
    }

    [Fact]
    public void DuplicateJsonMembersAreRejected()
    {
        var json = Encoding.UTF8.GetString(ReadFixture());
        json = json.Replace(
            "  \"format\": \"creator-library.project-revision\",",
            "  \"format\": \"creator-library.project-revision\",\n  \"format\": \"different\",",
            StringComparison.Ordinal);

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            Encoding.UTF8.GetBytes(json),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem.Problem == CreatorLibraryProblem.DuplicateMember);
    }

    [Fact]
    public void AssetDescriptorRoundTripsAndRejectsMismatchedMeaning()
    {
        var asset = new CreatorLibraryAsset
        {
            Format = CreatorLibraryJson.AssetFormat,
            FormatVersion = CreatorLibraryJson.FormatVersion,
            AssetId = "asset_fixture_export",
            AssetVersion = 1,
            Kind = CreatorLibraryAssetKind.Video,
            Role = CreatorLibraryAssetRole.Export,
            Name = "Launch.mp4",
            MimeType = "video/mp4",
            Bytes = 128,
            Sha256 = new string('0', 64),
            Media = new CreatorLibraryMedia
            {
                DurationMilliseconds = 30_000,
                Width = 1080,
                Height = 1920,
                FrameRate = 30,
                AudioChannels = 2,
                SampleRate = 48_000,
                Container = "mp4",
                VideoCodec = "h264",
                AudioCodec = "aac",
            },
        };

        var bytes = CreatorLibraryJson.SerializeAsset(asset);
        Assert.True(CreatorLibraryJson.TryReadAsset(bytes, out var read, out var problems), Problems(problems));
        Assert.Equal(asset, read);

        var problemsForMismatch = CreatorLibraryJson.Validate(asset with
        {
            Kind = CreatorLibraryAssetKind.Audio,
            Role = CreatorLibraryAssetRole.Export,
        });
        Assert.Contains(problemsForMismatch, problem => problem.Problem == CreatorLibraryProblem.InvalidAsset);
    }

    [Fact]
    public void OptionalNullMetadataIsOmittedFromStrictEnvelopes()
    {
        Assert.True(
            CreatorLibraryJson.TryReadProjectRevision(ReadFixture(), out var fixture, out var fixtureProblems),
            Problems(fixtureProblems));
        Assert.NotNull(fixture);
        var withoutBuild = fixture with
        {
            Editor = fixture.Editor with { ProducerBuild = null },
        };
        var projectJson = JsonNode.Parse(CreatorLibraryJson.SerializeProjectRevision(withoutBuild))!;
        Assert.False(projectJson["editor"]!.AsObject().ContainsKey("producerBuild"));

        var asset = new CreatorLibraryAsset
        {
            Format = CreatorLibraryJson.AssetFormat,
            FormatVersion = CreatorLibraryJson.FormatVersion,
            AssetId = "asset_artwork",
            AssetVersion = 1,
            Kind = CreatorLibraryAssetKind.Image,
            Role = CreatorLibraryAssetRole.Artwork,
            Name = "Logo.png",
            MimeType = "image/png",
            Bytes = 128,
            Sha256 = new string('0', 64),
            Media = new CreatorLibraryMedia { Width = 128 },
        };
        var assetJson = JsonNode.Parse(CreatorLibraryJson.SerializeAsset(asset))!;
        Assert.Equal(128, assetJson["media"]!["width"]!.GetValue<int>());
        Assert.False(assetJson["media"]!.AsObject().ContainsKey("height"));

        var withoutMedia = asset with { Media = null };
        var withoutMediaJson = JsonNode.Parse(CreatorLibraryJson.SerializeAsset(withoutMedia))!;
        Assert.False(withoutMediaJson.AsObject().ContainsKey("media"));
    }

    private static byte[] ReadFixture() =>
        File.ReadAllBytes(Path.Combine(
            AppContext.BaseDirectory,
            "ContractFixtures",
            "project-revision.v1.fixture.json"));

    private static JsonObject ParseFixture() => JsonNode.Parse(ReadFixture())!.AsObject();

    private static string Problems(IReadOnlyList<CreatorLibraryValidationProblem> problems) =>
        string.Join("; ", problems.Select(problem => $"{problem.Problem} at {problem.Path}"));
}
