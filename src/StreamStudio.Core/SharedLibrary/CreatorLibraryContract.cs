using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StreamStudio.Core.SharedLibrary;

/// <summary>An editor-owned project document plus the immutable library versions on which it depends.</summary>
public sealed record CreatorLibraryProjectRevision
{
    public required string Format { get; init; }

    public required int FormatVersion { get; init; }

    public required string ProjectId { get; init; }

    public required CreatorLibraryEditor Editor { get; init; }

    public required string? BaseRevision { get; init; }

    public required JsonElement Document { get; init; }

    public required IReadOnlyDictionary<string, CreatorLibraryAssetReference> Dependencies { get; init; }
}

public sealed record CreatorLibraryEditor
{
    public required string App { get; init; }

    public required int ProjectVersion { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ProducerBuild { get; init; }
}

public sealed record CreatorLibraryAssetReference
{
    public required string AssetId { get; init; }

    public required int AssetVersion { get; init; }
}

/// <summary>Metadata for one immutable, finalized library object; bytes travel separately.</summary>
public sealed record CreatorLibraryAsset
{
    public required string Format { get; init; }

    public required int FormatVersion { get; init; }

    public required string AssetId { get; init; }

    public required int AssetVersion { get; init; }

    public required CreatorLibraryAssetKind Kind { get; init; }

    public required CreatorLibraryAssetRole Role { get; init; }

    public required string Name { get; init; }

    public required string MimeType { get; init; }

    public required long Bytes { get; init; }

    public required string Sha256 { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CreatorLibraryMedia? Media { get; init; }
}

public sealed record CreatorLibraryMedia
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DurationMilliseconds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Width { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Height { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? FrameRate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SampleRate { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AudioChannels { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Container { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? VideoCodec { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AudioCodec { get; init; }
}

public enum CreatorLibraryAssetKind
{
    Video,
    Audio,
    Image,
}

public enum CreatorLibraryAssetRole
{
    Source,
    Recording,
    Clip,
    Export,
    Sound,
    Artwork,
}

public enum CreatorLibraryProblem
{
    InvalidJson,
    InvalidFormat,
    UnsupportedVersion,
    UnsupportedEditor,
    UnsupportedDocument,
    InvalidStructure,
    UnexpectedMember,
    DuplicateMember,
    TooLarge,
    InvalidId,
    InvalidName,
    InvalidDocument,
    InvalidAsset,
    MissingDependency,
    DuplicateId,
    UnreferencedDependency,
    DeviceSpecificData,
}

public sealed record CreatorLibraryValidationProblem(string Path, CreatorLibraryProblem Problem);

/// <summary>
/// Versioned, transport-independent manifests for the creator library. These methods perform no I/O and do not make
/// a local save, cloud upload, or cloud download succeed on behalf of the caller.
/// </summary>
public static class CreatorLibraryJson
{
    public const string ProjectRevisionFormat = "creator-library.project-revision";
    public const string AssetFormat = "creator-library.asset";
    public const string ReelForgeApp = "reelforge";
    public const int FormatVersion = 1;
    public const int ReelForgeProjectVersion = 1;
    public const int MaxManifestBytes = 16 * 1024 * 1024;
    public const int MaxReferences = 10_000;

    private static readonly HashSet<string> ProjectMembers = new(StringComparer.Ordinal)
    {
        "format",
        "formatVersion",
        "projectId",
        "editor",
        "baseRevision",
        "document",
        "dependencies",
    };

    private static readonly HashSet<string> EditorMembers = new(StringComparer.Ordinal)
    {
        "app",
        "projectVersion",
        "producerBuild",
    };

    private static readonly HashSet<string> AssetReferenceMembers = new(StringComparer.Ordinal)
    {
        "assetId",
        "assetVersion",
    };

    private static readonly HashSet<string> AssetMembers = new(StringComparer.Ordinal)
    {
        "format",
        "formatVersion",
        "assetId",
        "assetVersion",
        "kind",
        "role",
        "name",
        "mimeType",
        "bytes",
        "sha256",
        "media",
    };

    private static readonly HashSet<string> MediaMembers = new(StringComparer.Ordinal)
    {
        "durationMilliseconds",
        "width",
        "height",
        "frameRate",
        "sampleRate",
        "audioChannels",
        "container",
        "videoCodec",
        "audioCodec",
    };

    private static readonly HashSet<string> AssetKindTokens = new(StringComparer.Ordinal)
    {
        "video",
        "audio",
        "image",
    };

    private static readonly HashSet<string> AssetRoleTokens = new(StringComparer.Ordinal)
    {
        "source",
        "recording",
        "clip",
        "export",
        "sound",
        "artwork",
    };

    private static readonly JsonSerializerOptions ContractOptions = CreateContractOptions();

    private static readonly HashSet<string> DeviceSpecificMembers = new(StringComparer.OrdinalIgnoreCase)
    {
        "absolutePath",
        "directoryPath",
        "filePath",
        "localPath",
        "originalPath",
        "sourcePath",
    };

    private static readonly string[] ReelForgeTrackMembers =
    [
        "main",
        "overlays",
        "texts",
        "audios",
    ];

    public static byte[] SerializeProjectRevision(CreatorLibraryProjectRevision revision)
    {
        ArgumentNullException.ThrowIfNull(revision);
        var problems = Validate(revision);
        return Serialize(revision, problems);
    }

    public static byte[] SerializeAsset(CreatorLibraryAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var problems = Validate(asset);
        return Serialize(asset, problems);
    }

    public static bool TryReadProjectRevision(
        ReadOnlyMemory<byte> json,
        [NotNullWhen(true)] out CreatorLibraryProjectRevision? revision,
        out IReadOnlyList<CreatorLibraryValidationProblem> problems)
    {
        revision = null;
        if (!TryReadRoot(
                json,
                ProjectRevisionFormat,
                out var document,
                out problems))
        {
            document?.Dispose();
            return false;
        }

        using (document)
        {
            var root = document!.RootElement;
            var memberProblems = new List<CreatorLibraryValidationProblem>();
            ValidateProjectMembers(root, memberProblems);
            problems = memberProblems;
            if (memberProblems.Count > 0)
                return false;

            try
            {
                revision = JsonSerializer.Deserialize<CreatorLibraryProjectRevision>(root, ContractOptions);
            }
            catch (JsonException)
            {
                problems = [new("$", CreatorLibraryProblem.InvalidJson)];
                return false;
            }

            if (revision is null)
            {
                problems = [new("$", CreatorLibraryProblem.InvalidStructure)];
                return false;
            }

            problems = Validate(revision);
            if (problems.Count > 0)
            {
                revision = null;
                return false;
            }

            return true;
        }
    }

    public static bool TryReadAsset(
        ReadOnlyMemory<byte> json,
        [NotNullWhen(true)] out CreatorLibraryAsset? asset,
        out IReadOnlyList<CreatorLibraryValidationProblem> problems)
    {
        asset = null;
        if (!TryReadRoot(json, AssetFormat, out var document, out problems))
        {
            document?.Dispose();
            return false;
        }

        using (document)
        {
            var root = document!.RootElement;
            var memberProblems = new List<CreatorLibraryValidationProblem>();
            ValidateMembers(root, "$", AssetMembers, memberProblems);
            ValidateEnumToken(root, "kind", AssetKindTokens, "$.kind", memberProblems);
            ValidateEnumToken(root, "role", AssetRoleTokens, "$.role", memberProblems);
            if (root.TryGetProperty("media", out var media))
                ValidateMembers(media, "$.media", MediaMembers, memberProblems);
            problems = memberProblems;
            if (memberProblems.Count > 0)
                return false;

            try
            {
                asset = JsonSerializer.Deserialize<CreatorLibraryAsset>(root, ContractOptions);
            }
            catch (JsonException)
            {
                problems = [new("$", CreatorLibraryProblem.InvalidJson)];
                return false;
            }

            if (asset is null)
            {
                problems = [new("$", CreatorLibraryProblem.InvalidStructure)];
                return false;
            }

            problems = Validate(asset);
            if (problems.Count > 0)
            {
                asset = null;
                return false;
            }

            return true;
        }
    }

    public static IReadOnlyList<CreatorLibraryValidationProblem> Validate(CreatorLibraryProjectRevision revision)
    {
        ArgumentNullException.ThrowIfNull(revision);
        var problems = new List<CreatorLibraryValidationProblem>();
        ValidateHeader(revision.Format, revision.FormatVersion, ProjectRevisionFormat, problems);
        ValidateId(revision.ProjectId, "$.projectId", problems);
        if (revision.BaseRevision is { } baseRevision
            && (baseRevision.Length is 0 or > 256 || ContainsControl(baseRevision)))
            problems.Add(new("$.baseRevision", CreatorLibraryProblem.InvalidStructure));

        if (revision.Editor is null)
        {
            problems.Add(new("$.editor", CreatorLibraryProblem.InvalidStructure));
        }
        else
        {
            if (!string.Equals(revision.Editor.App, ReelForgeApp, StringComparison.Ordinal))
                problems.Add(new("$.editor.app", CreatorLibraryProblem.UnsupportedEditor));
            if (revision.Editor.ProjectVersion != ReelForgeProjectVersion)
                problems.Add(new("$.editor.projectVersion", CreatorLibraryProblem.UnsupportedDocument));
            var build = revision.Editor.ProducerBuild;
            if (build is not null && (build.Length is 0 or > 200 || ContainsControl(build)))
                problems.Add(new("$.editor.producerBuild", CreatorLibraryProblem.InvalidStructure));
        }

        var documentProblems = ValidateDocument(
            revision.Document,
            revision.ProjectId,
            revision.Editor?.ProjectVersion,
            "$.document");
        problems.AddRange(documentProblems);

        if (revision.Dependencies is null)
        {
            problems.Add(new("$.dependencies", CreatorLibraryProblem.InvalidStructure));
            return problems;
        }

        if (revision.Dependencies.Count > MaxReferences)
            problems.Add(new("$.dependencies", CreatorLibraryProblem.TooLarge));

        var dependencyIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (documentMediaId, reference) in revision.Dependencies)
        {
            var path = $"$.dependencies.{documentMediaId}";
            ValidateId(documentMediaId, "$.dependencies key", problems);
            if (!dependencyIds.Add(documentMediaId ?? string.Empty))
                problems.Add(new(path, CreatorLibraryProblem.DuplicateId));
            if (reference is null)
            {
                problems.Add(new(path, CreatorLibraryProblem.MissingDependency));
                continue;
            }

            ValidateId(reference.AssetId, path + ".assetId", problems);
            if (reference.AssetVersion < 1)
                problems.Add(new(path + ".assetVersion", CreatorLibraryProblem.InvalidStructure));
        }

        var documentMediaIds = CollectDocumentMediaIds(revision.Document);
        foreach (var mediaId in documentMediaIds)
        {
            if (!dependencyIds.Contains(mediaId))
                problems.Add(new($"$.dependencies.{mediaId}", CreatorLibraryProblem.MissingDependency));
        }

        foreach (var mediaId in dependencyIds)
        {
            if (!documentMediaIds.Contains(mediaId))
                problems.Add(new($"$.dependencies.{mediaId}", CreatorLibraryProblem.UnreferencedDependency));
        }

        return problems;
    }

    public static IReadOnlyList<CreatorLibraryValidationProblem> Validate(CreatorLibraryAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        var problems = new List<CreatorLibraryValidationProblem>();
        ValidateHeader(asset.Format, asset.FormatVersion, AssetFormat, problems);
        ValidateId(asset.AssetId, "$.assetId", problems);
        if (asset.AssetVersion < 1)
            problems.Add(new("$.assetVersion", CreatorLibraryProblem.InvalidStructure));
        ValidateName(asset.Name, "$.name", problems);
        if (asset.Bytes <= 0)
            problems.Add(new("$.bytes", CreatorLibraryProblem.InvalidAsset));
        if (!IsMimeType(asset.MimeType))
            problems.Add(new("$.mimeType", CreatorLibraryProblem.InvalidAsset));
        if (!IsSha256(asset.Sha256))
            problems.Add(new("$.sha256", CreatorLibraryProblem.InvalidAsset));
        if (!Enum.IsDefined(asset.Kind)
            || !Enum.IsDefined(asset.Role)
            || !MimeMatchesKind(asset.MimeType, asset.Kind)
            || !RoleMatchesKind(asset.Role, asset.Kind))
            problems.Add(new("$", CreatorLibraryProblem.InvalidAsset));
        if (asset.Media is not null && !IsValidMedia(asset.Media))
            problems.Add(new("$.media", CreatorLibraryProblem.InvalidAsset));
        return problems;
    }

    private static byte[] Serialize<T>(T value, IReadOnlyList<CreatorLibraryValidationProblem> problems)
    {
        if (problems.Count > 0)
        {
            var first = problems[0];
            throw new InvalidDataException($"{first.Problem} at {first.Path}");
        }

        var json = JsonSerializer.SerializeToUtf8Bytes(value, ContractOptions);
        if (json.Length > MaxManifestBytes)
            throw new InvalidDataException($"{CreatorLibraryProblem.TooLarge} at $");
        return json;
    }

    private static JsonSerializerOptions CreateContractOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            NumberHandling = JsonNumberHandling.Strict,
            PropertyNameCaseInsensitive = false,
        };
        options.Converters.Add(new JsonStringEnumConverter<CreatorLibraryAssetKind>(
            JsonNamingPolicy.CamelCase,
            allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<CreatorLibraryAssetRole>(
            JsonNamingPolicy.CamelCase,
            allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private static bool TryReadRoot(
        ReadOnlyMemory<byte> json,
        string expectedFormat,
        out JsonDocument? document,
        out IReadOnlyList<CreatorLibraryValidationProblem> problems)
    {
        document = null;
        if (json.IsEmpty)
        {
            problems = [new("$", CreatorLibraryProblem.InvalidJson)];
            return false;
        }

        if (json.Length > MaxManifestBytes)
        {
            problems = [new("$", CreatorLibraryProblem.TooLarge)];
            return false;
        }

        try
        {
            document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                problems = [new("$", CreatorLibraryProblem.InvalidStructure)];
                return false;
            }

            var structuralProblems = new List<CreatorLibraryValidationProblem>();
            FindDuplicateMembers(root, "$", structuralProblems);
            if (structuralProblems.Count > 0)
            {
                problems = structuralProblems;
                return false;
            }

            if (!root.TryGetProperty("format", out var format)
                || format.ValueKind != JsonValueKind.String
                || !string.Equals(format.GetString(), expectedFormat, StringComparison.Ordinal))
            {
                problems = [new("$.format", CreatorLibraryProblem.InvalidFormat)];
                return false;
            }

            if (!root.TryGetProperty("formatVersion", out var version)
                || version.ValueKind != JsonValueKind.Number
                || !version.TryGetInt32(out var number))
            {
                problems = [new("$.formatVersion", CreatorLibraryProblem.InvalidStructure)];
                return false;
            }

            if (number != FormatVersion)
            {
                problems = [new("$.formatVersion", CreatorLibraryProblem.UnsupportedVersion)];
                return false;
            }

            problems = structuralProblems;
            return true;
        }
        catch (JsonException)
        {
            document?.Dispose();
            document = null;
            problems = [new("$", CreatorLibraryProblem.InvalidJson)];
            return false;
        }
    }

    private static void ValidateProjectMembers(
        JsonElement root,
        List<CreatorLibraryValidationProblem> problems)
    {
        ValidateMembers(root, "$", ProjectMembers, problems);
        if (root.TryGetProperty("editor", out var editor))
            ValidateMembers(editor, "$.editor", EditorMembers, problems);
        if (root.TryGetProperty("dependencies", out var dependencies)
            && dependencies.ValueKind == JsonValueKind.Object)
        {
            foreach (var dependency in dependencies.EnumerateObject())
                ValidateMembers(
                    dependency.Value,
                    "$.dependencies." + dependency.Name,
                    AssetReferenceMembers,
                    problems);
        }
    }

    private static void ValidateMembers(
        JsonElement value,
        string path,
        IReadOnlySet<string> allowed,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new(path, CreatorLibraryProblem.InvalidStructure));
            return;
        }

        foreach (var member in value.EnumerateObject())
        {
            if (!allowed.Contains(member.Name))
                problems.Add(new(path + "." + member.Name, CreatorLibraryProblem.UnexpectedMember));
        }
    }

    private static void ValidateEnumToken(
        JsonElement value,
        string memberName,
        IReadOnlySet<string> allowed,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!value.TryGetProperty(memberName, out var member))
            return;

        var token = member.ValueKind == JsonValueKind.String ? member.GetString() : null;
        if (token is null || !allowed.Contains(token))
            problems.Add(new(path, CreatorLibraryProblem.InvalidAsset));
    }

    private static void ValidateHeader(
        string? format,
        int version,
        string expectedFormat,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!string.Equals(format, expectedFormat, StringComparison.Ordinal))
            problems.Add(new("$.format", CreatorLibraryProblem.InvalidFormat));
        if (version != FormatVersion)
            problems.Add(new("$.formatVersion", CreatorLibraryProblem.UnsupportedVersion));
    }

    private static List<CreatorLibraryValidationProblem> ValidateDocument(
        JsonElement document,
        string? expectedProjectId,
        int? projectVersion,
        string path)
    {
        var problems = new List<CreatorLibraryValidationProblem>();
        if (document.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new(path, CreatorLibraryProblem.InvalidDocument));
            return problems;
        }

        if (!document.TryGetProperty("id", out var id)
            || id.ValueKind != JsonValueKind.String
            || !string.Equals(id.GetString(), expectedProjectId, StringComparison.Ordinal))
            problems.Add(new(path + ".id", CreatorLibraryProblem.InvalidDocument));
        if (!document.TryGetProperty("name", out var name)
            || name.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(name.GetString())
            || name.GetString()!.Length > 200
            || ContainsControl(name.GetString()!))
            problems.Add(new(path + ".name", CreatorLibraryProblem.InvalidDocument));
        if (!document.TryGetProperty("version", out var version)
            || version.ValueKind != JsonValueKind.Number
            || !version.TryGetDouble(out var number)
            || !double.IsFinite(number)
            || projectVersion is not { } expectedProjectVersion
            || number != expectedProjectVersion)
            problems.Add(new(path + ".version", CreatorLibraryProblem.UnsupportedDocument));

        RequireNumber(document, "createdAt", path, problems);
        RequireNumber(document, "updatedAt", path, problems);
        RequireString(
            document,
            "aspect",
            path,
            problems,
            ["9:16", "16:9", "1:1", "4:5", "3:4", "4:3", "21:9"]);
        RequireNumber(document, "fps", path, problems, minimum: 0, minimumExclusive: true);
        ValidateBackground(document, path, problems);

        foreach (var track in ReelForgeTrackMembers)
        {
            if (!RequireMember(document, track, JsonValueKind.Array, path, problems, out var items))
                continue;

            var index = 0;
            foreach (var item in items.EnumerateArray())
            {
                var itemPath = $"{path}.{track}[{index++}]";
                if (item.ValueKind != JsonValueKind.Object)
                {
                    problems.Add(new(itemPath, CreatorLibraryProblem.InvalidDocument));
                    continue;
                }

                ValidateTimelineItem(item, track, itemPath, problems);
            }
        }

        FindDuplicateMembers(document, path, problems);
        FindDeviceSpecificMembers(document, path, problems);
        return problems;
    }

    private static void ValidateBackground(
        JsonElement document,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!RequireMember(
                document,
                "background",
                JsonValueKind.Object,
                path,
                problems,
                out var background))
            return;

        var backgroundPath = path + ".background";
        RequireString(background, "mode", backgroundPath, problems, ["blur", "color"]);
        RequireString(background, "color", backgroundPath, problems);
        RequireNumber(background, "blur", backgroundPath, problems, minimum: 0);
    }

    private static void ValidateTimelineItem(
        JsonElement item,
        string track,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        RequireId(item, "id", path, problems);
        RequireNumber(item, "start", path, problems, minimum: 0);
        RequireNumber(item, "duration", path, problems, minimum: 0, minimumExclusive: true);
        RequireInteger(item, "lane", path, problems, minimum: 0);

        if (!RequireMember(item, "type", JsonValueKind.String, path, problems, out var typeElement))
            return;

        var type = typeElement.GetString()!;
        var supported = track switch
        {
            "main" or "overlays" => type is "video" or "image" or "color",
            "texts" => type == "text",
            "audios" => type == "audio",
            _ => false,
        };
        if (!supported)
        {
            problems.Add(new(path + ".type", CreatorLibraryProblem.InvalidDocument));
            return;
        }

        switch (type)
        {
            case "video":
                ValidateVisualItem(item, path, problems);
                ValidateAudioProperties(item, path, problems);
                RequireId(item, "mediaId", path, problems);
                RequireNumber(item, "in", path, problems, minimum: 0);
                RequireNumber(item, "speed", path, problems, minimum: 0, minimumExclusive: true);
                ValidateOptionalTransition(item, path, problems);
                break;
            case "image":
                ValidateVisualItem(item, path, problems);
                RequireId(item, "mediaId", path, problems);
                ValidateOptionalTransition(item, path, problems);
                break;
            case "color":
                ValidateVisualItem(item, path, problems);
                RequireString(item, "color", path, problems);
                ValidateOptionalTransition(item, path, problems);
                break;
            case "text":
                ValidateVisualItem(item, path, problems);
                RequireString(item, "text", path, problems);
                ValidateTextStyle(item, path, problems);
                ValidateOptionalBoolean(item, "caption", path, problems);
                ValidateOptionalWords(item, path, problems);
                break;
            case "audio":
                ValidateAudioProperties(item, path, problems);
                RequireId(item, "mediaId", path, problems);
                RequireNumber(item, "in", path, problems, minimum: 0);
                RequireNumber(item, "speed", path, problems, minimum: 0, minimumExclusive: true);
                RequireString(item, "role", path, problems, ["music", "voice", "sfx", "extracted"]);
                RequireString(item, "name", path, problems);
                break;
        }
    }

    private static void ValidateVisualItem(
        JsonElement item,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (RequireMember(
                item,
                "transform",
                JsonValueKind.Object,
                path,
                problems,
                out var transform))
        {
            var transformPath = path + ".transform";
            RequireNumber(transform, "x", transformPath, problems);
            RequireNumber(transform, "y", transformPath, problems);
            RequireNumber(transform, "scale", transformPath, problems, minimum: 0, minimumExclusive: true);
            RequireNumber(transform, "rotation", transformPath, problems);
        }

        RequireNumber(item, "opacity", path, problems, minimum: 0, maximum: 1);
        RequireBoolean(item, "flipH", path, problems);
        RequireBoolean(item, "flipV", path, problems);
        RequireString(item, "fit", path, problems, ["fit", "fill"]);

        if (RequireMember(item, "crop", JsonValueKind.Object, path, problems, out var crop))
        {
            var cropPath = path + ".crop";
            RequireNumber(crop, "l", cropPath, problems);
            RequireNumber(crop, "t", cropPath, problems);
            RequireNumber(crop, "r", cropPath, problems);
            RequireNumber(crop, "b", cropPath, problems);
        }

        RequireString(item, "filter", path, problems);
        RequireNumber(item, "filterAmount", path, problems);

        if (RequireMember(item, "adjust", JsonValueKind.Object, path, problems, out var adjust))
        {
            RequireProperties(
                adjust,
                path + ".adjust",
                problems,
                [
                    "brightness",
                    "contrast",
                    "saturation",
                    "exposure",
                    "temperature",
                    "tint",
                    "highlights",
                    "shadows",
                    "fade",
                    "vignette",
                    "grain",
                    "sharpen",
                ]);
        }

        ValidateAnimation(item, "animIn", path, problems);
        ValidateAnimation(item, "animOut", path, problems);
        RequireString(
            item,
            "motion",
            path,
            problems,
            ["none", "zoomIn", "zoomOut", "panLeft", "panRight", "panUp", "panDown"]);

        if (RequireMember(
                item,
                "keyframes",
                JsonValueKind.Array,
                path,
                problems,
                out var keyframes))
        {
            var index = 0;
            foreach (var keyframe in keyframes.EnumerateArray())
            {
                var keyframePath = $"{path}.keyframes[{index++}]";
                if (keyframe.ValueKind != JsonValueKind.Object)
                {
                    problems.Add(new(keyframePath, CreatorLibraryProblem.InvalidDocument));
                    continue;
                }

                RequireProperties(
                    keyframe,
                    keyframePath,
                    problems,
                    ["t", "x", "y", "scale", "rotation", "opacity"]);
            }
        }

        RequireString(item, "blend", path, problems, ["normal", "screen", "multiply", "add"]);

        if (RequireMember(item, "mask", JsonValueKind.Object, path, problems, out var mask))
        {
            var maskPath = path + ".mask";
            RequireString(mask, "shape", maskPath, problems, ["none", "circle", "rounded"]);
            RequireNumber(mask, "radius", maskPath, problems);
            RequireNumber(mask, "feather", maskPath, problems);
        }

        ValidateOptionalBackgroundRemoval(item, path, problems);

        if (RequireMember(item, "chroma", JsonValueKind.Object, path, problems, out var chroma))
        {
            RequireProperties(
                chroma,
                path + ".chroma",
                problems,
                ["enabled", "color", "similarity", "smoothness"]);
        }
    }

    private static void ValidateAudioProperties(
        JsonElement item,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        RequireNumber(item, "volume", path, problems, minimum: 0);
        RequireBoolean(item, "muted", path, problems);
        RequireNumber(item, "fadeIn", path, problems, minimum: 0);
        RequireNumber(item, "fadeOut", path, problems, minimum: 0);
    }

    private static void ValidateTextStyle(
        JsonElement item,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!RequireMember(item, "style", JsonValueKind.Object, path, problems, out var style))
            return;

        RequireProperties(
            style,
            path + ".style",
            problems,
            [
                "font",
                "weight",
                "italic",
                "size",
                "color",
                "align",
                "stroke",
                "strokeWidth",
                "bg",
                "bgOpacity",
                "bgRadius",
                "shadow",
                "shadowBlur",
                "uppercase",
                "letterSpacing",
                "lineHeight",
                "maxWidth",
                "highlight",
                "highlightOn",
            ]);
    }

    private static void ValidateOptionalWords(
        JsonElement item,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!item.TryGetProperty("words", out var words))
            return;
        if (words.ValueKind != JsonValueKind.Array)
        {
            problems.Add(new(path + ".words", CreatorLibraryProblem.InvalidDocument));
            return;
        }

        var index = 0;
        foreach (var word in words.EnumerateArray())
        {
            var wordPath = $"{path}.words[{index++}]";
            if (word.ValueKind != JsonValueKind.Object)
            {
                problems.Add(new(wordPath, CreatorLibraryProblem.InvalidDocument));
                continue;
            }

            RequireProperties(word, wordPath, problems, ["text", "start", "end"]);
        }
    }

    private static void ValidateAnimation(
        JsonElement item,
        string member,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!RequireMember(item, member, JsonValueKind.Object, path, problems, out var animation))
            return;

        var animationPath = path + "." + member;
        RequireString(
            animation,
            "type",
            animationPath,
            problems,
            [
                "none",
                "fade",
                "zoomIn",
                "zoomOut",
                "slideUp",
                "slideDown",
                "slideLeft",
                "slideRight",
                "pop",
                "spin",
                "typewriter",
            ]);
        RequireNumber(animation, "duration", animationPath, problems, minimum: 0);
    }

    private static void ValidateOptionalTransition(
        JsonElement item,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!item.TryGetProperty("transition", out var transition))
            return;
        if (transition.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new(path + ".transition", CreatorLibraryProblem.InvalidDocument));
            return;
        }

        var transitionPath = path + ".transition";
        RequireString(
            transition,
            "type",
            transitionPath,
            problems,
            [
                "none",
                "fade",
                "black",
                "white",
                "slideLeft",
                "slideRight",
                "slideUp",
                "slideDown",
                "wipeLeft",
                "wipeRight",
                "wipeUp",
                "wipeDown",
                "zoomIn",
                "zoomOut",
                "spin",
                "circle",
                "blur",
            ]);
        RequireNumber(transition, "duration", transitionPath, problems, minimum: 0);
    }

    private static void ValidateOptionalBackgroundRemoval(
        JsonElement item,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!item.TryGetProperty("backgroundRemoval", out var backgroundRemoval))
            return;
        if (backgroundRemoval.ValueKind != JsonValueKind.Object)
        {
            problems.Add(new(path + ".backgroundRemoval", CreatorLibraryProblem.InvalidDocument));
            return;
        }

        var backgroundRemovalPath = path + ".backgroundRemoval";
        RequireString(
            backgroundRemoval,
            "mode",
            backgroundRemovalPath,
            problems,
            ["off", "color", "subject"]);
        RequireString(backgroundRemoval, "color", backgroundRemovalPath, problems);
        RequireNumber(backgroundRemoval, "similarity", backgroundRemovalPath, problems);
        RequireNumber(backgroundRemoval, "smoothness", backgroundRemovalPath, problems);
        RequireNumber(backgroundRemoval, "feather", backgroundRemovalPath, problems);
    }

    private static bool RequireMember(
        JsonElement value,
        string member,
        JsonValueKind kind,
        string path,
        List<CreatorLibraryValidationProblem> problems,
        out JsonElement result)
    {
        if (!value.TryGetProperty(member, out result) || result.ValueKind != kind)
        {
            problems.Add(new(path + "." + member, CreatorLibraryProblem.InvalidDocument));
            result = default;
            return false;
        }

        return true;
    }

    private static void RequireId(
        JsonElement value,
        string member,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!RequireMember(
                value,
                member,
                JsonValueKind.String,
                path,
                problems,
                out var memberValue)
            || IsOpaqueId(memberValue.GetString()))
            return;

        problems.Add(new(path + "." + member, CreatorLibraryProblem.InvalidDocument));
    }

    private static void RequireString(
        JsonElement value,
        string member,
        string path,
        List<CreatorLibraryValidationProblem> problems) =>
        RequireString(value, member, path, problems, []);

    private static void RequireString(
        JsonElement value,
        string member,
        string path,
        List<CreatorLibraryValidationProblem> problems,
        ReadOnlySpan<string> allowedValues)
    {
        if (!RequireMember(
                value,
                member,
                JsonValueKind.String,
                path,
                problems,
                out var memberValue))
            return;

        if (allowedValues.IsEmpty || allowedValues.Contains(memberValue.GetString()!, StringComparer.Ordinal))
            return;

        problems.Add(new(path + "." + member, CreatorLibraryProblem.InvalidDocument));
    }

    private static void RequireBoolean(
        JsonElement value,
        string member,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (!value.TryGetProperty(member, out var memberValue)
            || memberValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            problems.Add(new(path + "." + member, CreatorLibraryProblem.InvalidDocument));
    }

    private static void RequireNumber(
        JsonElement value,
        string member,
        string path,
        List<CreatorLibraryValidationProblem> problems,
        double? minimum = null,
        bool minimumExclusive = false,
        double? maximum = null)
    {
        if (!RequireMember(
                value,
                member,
                JsonValueKind.Number,
                path,
                problems,
                out var memberValue)
            || (minimum is null && maximum is null))
            return;

        var valid = memberValue.TryGetDouble(out var number) && double.IsFinite(number);
        if (minimum is { } lowerBound)
            valid &= minimumExclusive ? number > lowerBound : number >= lowerBound;
        if (maximum is { } upperBound)
            valid &= number <= upperBound;
        if (!valid)
            problems.Add(new(path + "." + member, CreatorLibraryProblem.InvalidDocument));
    }

    private static void RequireInteger(
        JsonElement value,
        string member,
        string path,
        List<CreatorLibraryValidationProblem> problems,
        double? minimum = null)
    {
        if (!RequireMember(
                value,
                member,
                JsonValueKind.Number,
                path,
                problems,
                out var memberValue))
            return;

        var valid = memberValue.TryGetDouble(out var number)
            && double.IsFinite(number)
            && Math.Truncate(number) == number;
        if (minimum is { } lowerBound)
            valid &= number >= lowerBound;
        if (!valid)
            problems.Add(new(path + "." + member, CreatorLibraryProblem.InvalidDocument));
    }

    private static void ValidateOptionalBoolean(
        JsonElement value,
        string member,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (value.TryGetProperty(member, out var memberValue)
            && memberValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            problems.Add(new(path + "." + member, CreatorLibraryProblem.InvalidDocument));
    }

    private static void RequireProperties(
        JsonElement value,
        string path,
        List<CreatorLibraryValidationProblem> problems,
        ReadOnlySpan<string> members)
    {
        foreach (var member in members)
        {
            if (!value.TryGetProperty(member, out _))
                problems.Add(new(path + "." + member, CreatorLibraryProblem.InvalidDocument));
        }
    }

    private static HashSet<string> CollectDocumentMediaIds(JsonElement document)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (document.ValueKind != JsonValueKind.Object)
            return result;

        foreach (var track in ReelForgeTrackMembers)
        {
            if (!document.TryGetProperty(track, out var items) || items.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("mediaId", out var mediaId)
                    && mediaId.ValueKind == JsonValueKind.String
                    && mediaId.GetString() is { Length: > 0 } id)
                    result.Add(id);
            }
        }

        return result;
    }

    private static void FindDeviceSpecificMembers(
        JsonElement node,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in node.EnumerateObject())
            {
                var memberPath = path + "." + property.Name;
                if (DeviceSpecificMembers.Contains(property.Name))
                    problems.Add(new(memberPath, CreatorLibraryProblem.DeviceSpecificData));
                FindDeviceSpecificMembers(property.Value, memberPath, problems);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var value in node.EnumerateArray())
                FindDeviceSpecificMembers(value, $"{path}[{index++}]", problems);
        }
    }

    private static void FindDuplicateMembers(
        JsonElement node,
        string path,
        List<CreatorLibraryValidationProblem> problems)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in node.EnumerateObject())
            {
                var memberPath = path + "." + property.Name;
                if (!names.Add(property.Name))
                    problems.Add(new(memberPath, CreatorLibraryProblem.DuplicateMember));
                FindDuplicateMembers(property.Value, memberPath, problems);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var value in node.EnumerateArray())
                FindDuplicateMembers(value, $"{path}[{index++}]", problems);
        }
    }

    private static void ValidateId(string? value, string path, List<CreatorLibraryValidationProblem> problems)
    {
        if (!IsOpaqueId(value))
            problems.Add(new(path, CreatorLibraryProblem.InvalidId));
    }

    private static void ValidateName(string? value, string path, List<CreatorLibraryValidationProblem> problems)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 200 || ContainsControl(value))
            problems.Add(new(path, CreatorLibraryProblem.InvalidName));
    }

    private static bool IsOpaqueId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 200 || !char.IsAsciiLetterOrDigit(value[0]))
            return false;

        return value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.');
    }

    private static bool IsMimeType(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 200)
            return false;

        var slash = value.IndexOf('/');
        if (slash < 1
            || slash == value.Length - 1
            || slash != value.LastIndexOf('/')
            || !IsMimeTokenStart(value[0])
            || !IsMimeSubTypeStart(value[slash + 1]))
            return false;

        return value.All(character =>
            char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character is '/' or '!' or '#' or '$' or '&' or '^' or '_' or '.' or '+' or '-');
    }

    private static bool IsMimeTokenStart(char value) =>
        char.IsAsciiLetterLower(value) || char.IsAsciiDigit(value);

    private static bool IsMimeSubTypeStart(char value) => IsMimeTokenStart(value);

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(character =>
            char.IsAsciiDigit(character) || character is >= 'a' and <= 'f');

    private static bool MimeMatchesKind(string? mimeType, CreatorLibraryAssetKind kind)
    {
        if (mimeType is null)
            return false;

        var prefix = kind switch
        {
            CreatorLibraryAssetKind.Video => "video/",
            CreatorLibraryAssetKind.Audio => "audio/",
            CreatorLibraryAssetKind.Image => "image/",
            _ => string.Empty,
        };
        return prefix.Length > 0 && mimeType.StartsWith(prefix, StringComparison.Ordinal);
    }

    private static bool RoleMatchesKind(CreatorLibraryAssetRole role, CreatorLibraryAssetKind kind) => role switch
    {
        CreatorLibraryAssetRole.Source => true,
        CreatorLibraryAssetRole.Recording or CreatorLibraryAssetRole.Clip =>
            kind is CreatorLibraryAssetKind.Video or CreatorLibraryAssetKind.Audio,
        CreatorLibraryAssetRole.Export => true,
        CreatorLibraryAssetRole.Sound => kind == CreatorLibraryAssetKind.Audio,
        CreatorLibraryAssetRole.Artwork => kind is CreatorLibraryAssetKind.Image or CreatorLibraryAssetKind.Video,
        _ => false,
    };

    private static bool IsValidMedia(CreatorLibraryMedia media) =>
        Positive(media.DurationMilliseconds)
        && Positive(media.Width)
        && Positive(media.Height)
        && (media.FrameRate is null || media.FrameRate is > 0 && double.IsFinite(media.FrameRate.Value))
        && Positive(media.SampleRate)
        && Positive(media.AudioChannels)
        && !HasInvalidMediaText(media.Container)
        && !HasInvalidMediaText(media.VideoCodec)
        && !HasInvalidMediaText(media.AudioCodec);

    private static bool Positive(int? value) => value is null or > 0;

    private static bool HasInvalidMediaText(string? value) =>
        value is not null && (value.Length is 0 or > 200 || ContainsControl(value));

    private static bool ContainsControl(string value) => value.Any(char.IsControl);
}
