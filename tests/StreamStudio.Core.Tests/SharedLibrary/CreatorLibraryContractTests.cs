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

    [Theory]
    [InlineData("editor")]
    [InlineData("dependency")]
    public void ProjectReaderRejectsQuotedVersionNumbers(string location)
    {
        var node = ParseFixture();
        if (location == "editor")
            node["editor"]!["projectVersion"] = "1";
        else
            node["dependencies"]!["m_fixture_intro"]!["assetVersion"] = "1";

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem.Problem == CreatorLibraryProblem.InvalidJson);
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

    [Theory]
    [InlineData("id")]
    [InlineData("name")]
    [InlineData("createdAt")]
    [InlineData("updatedAt")]
    [InlineData("version")]
    [InlineData("aspect")]
    [InlineData("fps")]
    [InlineData("background")]
    [InlineData("main")]
    [InlineData("overlays")]
    [InlineData("texts")]
    [InlineData("audios")]
    public void ProjectDocumentRequiresEveryV1Field(string member)
    {
        var node = ParseFixture();
        node["document"]!.AsObject().Remove(member);

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem.Path == "$.document." + member);
    }

    [Fact]
    public void ProjectDocumentFieldsUseTheirV1Types()
    {
        var node = ParseFixture();
        node["document"]!["createdAt"] = "1700000000000";
        node["document"]!["updatedAt"] = false;
        node["document"]!["aspect"] = 916;
        node["document"]!["fps"] = "30";
        node["document"]!["background"] = new JsonArray();

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.All(
            ["createdAt", "updatedAt", "aspect", "fps", "background"],
            member => Assert.Contains(
                problems,
                problem => problem.Path == "$.document." + member));
    }

    [Fact]
    public void EmptyTimelineItemsAreRejected()
    {
        var node = ParseFixture();
        node["document"]!["main"]![0] = new JsonObject();

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(
            problems,
            problem => problem.Path == "$.document.main[0].id");
        Assert.Contains(
            problems,
            problem => problem.Path == "$.document.main[0].type");
    }

    [Fact]
    public void InvalidTimelineItemFieldsAreRejected()
    {
        var node = ParseFixture();
        var video = node["document"]!["main"]![0]!;
        video["start"] = "0";
        video["lane"] = 0.5;
        video["muted"] = "false";
        video["transform"]!["x"] = true;

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.All(
            ["start", "lane", "muted", "transform.x"],
            member => Assert.Contains(
                problems,
                problem => problem.Path == "$.document.main[0]." + member));
    }

    [Fact]
    public void VideoWithoutItsMediaIdOrDependencyIsRejected()
    {
        var node = ParseFixture();
        node["document"]!["main"]![0]!.AsObject().Remove("mediaId");
        node["dependencies"]!.AsObject().Remove("m_fixture_intro");

        Assert.False(CreatorLibraryJson.TryReadProjectRevision(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem is
        {
            Problem: CreatorLibraryProblem.InvalidDocument,
            Path: "$.document.main[0].mediaId",
        });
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
        var asset = CreateAsset();

        var bytes = CreatorLibraryJson.SerializeAsset(asset);
        var json = JsonNode.Parse(bytes)!;
        Assert.Equal("video", json["kind"]!.GetValue<string>());
        Assert.Equal("export", json["role"]!.GetValue<string>());
        Assert.True(CreatorLibraryJson.TryReadAsset(bytes, out var read, out var problems), Problems(problems));
        Assert.Equal(asset, read);
        Assert.True(JsonNode.DeepEquals(
            json,
            JsonNode.Parse(CreatorLibraryJson.SerializeAsset(read))));

        var problemsForMismatch = CreatorLibraryJson.Validate(asset with
        {
            Kind = CreatorLibraryAssetKind.Audio,
            Role = CreatorLibraryAssetRole.Export,
        });
        Assert.Contains(problemsForMismatch, problem => problem.Problem == CreatorLibraryProblem.InvalidAsset);
    }

    [Theory]
    [InlineData("assetVersion")]
    [InlineData("bytes")]
    public void AssetReaderRejectsQuotedNumbers(string member)
    {
        var node = JsonNode.Parse(CreatorLibraryJson.SerializeAsset(CreateAsset()))!.AsObject();
        node[member] = "1";

        Assert.False(CreatorLibraryJson.TryReadAsset(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem.Problem == CreatorLibraryProblem.InvalidJson);
    }

    [Theory]
    [InlineData("kind", "0")]
    [InlineData("role", "0")]
    [InlineData("kind", "\"VIDEO\"")]
    [InlineData("role", "\"EXPORT\"")]
    public void AssetReaderRejectsNonCanonicalEnumTokens(string member, string token)
    {
        var node = JsonNode.Parse(CreatorLibraryJson.SerializeAsset(CreateAsset()))!.AsObject();
        node[member] = JsonNode.Parse(token);

        Assert.False(CreatorLibraryJson.TryReadAsset(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem is
        {
            Problem: CreatorLibraryProblem.InvalidAsset,
            Path: var path,
        } && path == "$." + member);
    }

    [Theory]
    [InlineData("container")]
    [InlineData("videoCodec")]
    [InlineData("audioCodec")]
    public void EmptyMediaTextIsRejectedByTheReaderAndWriter(string member)
    {
        var asset = CreateAsset();
        var invalidMedia = member switch
        {
            "container" => asset.Media! with { Container = string.Empty },
            "videoCodec" => asset.Media! with { VideoCodec = string.Empty },
            "audioCodec" => asset.Media! with { AudioCodec = string.Empty },
            _ => throw new ArgumentOutOfRangeException(nameof(member)),
        };
        var invalid = asset with { Media = invalidMedia };

        var exception = Assert.Throws<InvalidDataException>(
            () => CreatorLibraryJson.SerializeAsset(invalid));
        Assert.Contains("InvalidAsset at $.media", exception.Message, StringComparison.Ordinal);

        var node = JsonNode.Parse(CreatorLibraryJson.SerializeAsset(asset))!;
        node["media"]![member] = string.Empty;
        Assert.False(CreatorLibraryJson.TryReadAsset(
            JsonSerializer.SerializeToUtf8Bytes(node),
            out _,
            out var problems));
        Assert.Contains(problems, problem => problem is
        {
            Problem: CreatorLibraryProblem.InvalidAsset,
            Path: "$.media",
        });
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

    private static CreatorLibraryAsset CreateAsset() => new()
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

    private static byte[] ReadFixture() =>
        File.ReadAllBytes(Path.Combine(
            AppContext.BaseDirectory,
            "ContractFixtures",
            "project-revision.v1.fixture.json"));

    private static JsonObject ParseFixture() => JsonNode.Parse(ReadFixture())!.AsObject();

    private static string Problems(IReadOnlyList<CreatorLibraryValidationProblem> problems) =>
        string.Join("; ", problems.Select(problem => $"{problem.Problem} at {problem.Path}"));
}
