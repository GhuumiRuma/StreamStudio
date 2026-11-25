using System.Text.Json.Nodes;
using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Frontend;
using StreamStudio.Engine.Interop;
using StreamStudio.Engine.Requests;

namespace StreamStudio.Engine.Session;

/// <summary>Scene requests: the list, program and preview scenes, creating, renaming and removing scenes.</summary>
internal sealed partial class EngineSession
{
    private void RegisterScenes()
    {
        _router.Add("GetSceneList", GetSceneList);
        _router.Add("GetGroupList", GetGroupList);
        _router.Add("GetCurrentProgramScene", GetCurrentProgramScene);
        _router.Add("SetCurrentProgramScene", SetCurrentProgramScene, RouteFlags.Mutates);
        _router.Add("GetCurrentPreviewScene", GetCurrentPreviewScene);
        _router.Add("SetCurrentPreviewScene", SetCurrentPreviewScene, RouteFlags.Mutates);
        _router.Add("TriggerStudioModeTransition", TriggerStudioModeTransition, RouteFlags.Mutates);
        _router.Add("GetSceneTransitionList", GetSceneTransitionList);
        _router.Add("GetCurrentSceneTransition", GetCurrentSceneTransition);
        _router.Add("SetCurrentSceneTransition", SetCurrentSceneTransition, RouteFlags.Mutates);
        _router.Add("SetCurrentSceneTransitionDuration", SetCurrentSceneTransitionDuration, RouteFlags.Mutates);
        _router.Add("CreateScene", CreateScene, RouteFlags.Mutates);
        _router.Add("RemoveScene", RemoveScene, RouteFlags.Mutates);
        _router.Add("SetSceneName", SetSceneName, RouteFlags.Mutates);
    }

    private JsonNode? GetSceneList(RequestArgs args)
    {
        var collection = Collection;
        var program = collection.Program;
        var preview = collection.StudioMode ? collection.Preview : 0;
        return new JsonObject
        {
            ["currentProgramSceneName"] = program == 0 ? null : ObsObjects.Name(program),
            ["currentProgramSceneUuid"] = program == 0 ? null : ObsObjects.Uuid(program),
            ["currentPreviewSceneName"] = preview == 0 ? null : ObsObjects.Name(preview),
            ["currentPreviewSceneUuid"] = preview == 0 ? null : ObsObjects.Uuid(preview),
            ["scenes"] = collection.SceneListJson(),
        };
    }

    private JsonNode? GetGroupList(RequestArgs args)
    {
        var groups = new JsonArray();
        var scenes = ObsEnum.Scenes();
        try
        {
            foreach (var scene in scenes)
            {
                if (Obs.obs_source_is_group(scene))
                {
                    groups.Add((JsonNode?)ObsObjects.Name(scene));
                }
            }
        }
        finally
        {
            ObsEnum.DisposeAll(scenes);
        }

        return new JsonObject { ["groups"] = groups };
    }

    private JsonNode? GetCurrentProgramScene(RequestArgs args)
    {
        var program = Collection.Program;
        var name = program == 0 ? null : ObsObjects.Name(program);
        var uuid = program == 0 ? null : ObsObjects.Uuid(program);
        return new JsonObject
        {
            ["sceneName"] = name,
            ["sceneUuid"] = uuid,
            ["currentProgramSceneName"] = name,
            ["currentProgramSceneUuid"] = uuid,
        };
    }

    private JsonNode? SetCurrentProgramScene(RequestArgs args)
    {
        using var scene = args.Scene();
        if (!Collection.SetProgram(scene.Handle) && !Collection.Contains(scene.Handle))
        {
            throw new RequestFailure(EngineStatus.ResourceNotFound, "No scene was found by that name or UUID.");
        }

        return null;
    }

    private JsonNode? GetCurrentPreviewScene(RequestArgs args)
    {
        var collection = Collection;
        if (!collection.StudioMode)
        {
            throw StudioModeNotActive();
        }

        var preview = collection.Preview;
        var name = preview == 0 ? null : ObsObjects.Name(preview);
        var uuid = preview == 0 ? null : ObsObjects.Uuid(preview);
        return new JsonObject
        {
            ["sceneName"] = name,
            ["sceneUuid"] = uuid,
            ["currentPreviewSceneName"] = name,
            ["currentPreviewSceneUuid"] = uuid,
        };
    }

    private JsonNode? SetCurrentPreviewScene(RequestArgs args)
    {
        if (!Collection.StudioMode)
        {
            throw StudioModeNotActive();
        }

        using var scene = args.Scene();
        if (!Collection.SetPreview(scene.Handle) && !Collection.Contains(scene.Handle))
        {
            throw new RequestFailure(EngineStatus.ResourceNotFound, "No scene was found by that name or UUID.");
        }

        return null;
    }

    private JsonNode? TriggerStudioModeTransition(RequestArgs args)
    {
        if (!Collection.StudioMode)
        {
            throw StudioModeNotActive();
        }

        Collection.TriggerTransition();
        return null;
    }

    private JsonNode? GetSceneTransitionList(RequestArgs args)
    {
        var collection = Collection;
        return new JsonObject
        {
            ["currentSceneTransitionName"] = collection.TransitionName,
            ["currentSceneTransitionKind"] = collection.TransitionKind,
            ["currentSceneTransitionUuid"] = collection.TransitionUuid,
            ["transitions"] = collection.TransitionListJson(),
        };
    }

    private JsonNode? GetCurrentSceneTransition(RequestArgs args) => Collection.CurrentTransitionJson();

    private JsonNode? SetCurrentSceneTransition(RequestArgs args)
    {
        var name = args.String("transitionName");
        if (!Collection.SetTransition(name))
        {
            throw new RequestFailure(EngineStatus.ResourceNotFound, $"No transition was found by the name of `{name}`.");
        }

        return null;
    }

    private JsonNode? SetCurrentSceneTransitionDuration(RequestArgs args)
    {
        var durationMs = (int)args.Long(
            "transitionDuration",
            SceneCollection.MinTransitionDurationMs,
            SceneCollection.MaxTransitionDurationMs);
        Collection.TransitionDurationMs = durationMs;
        return null;
    }

    private JsonNode? CreateScene(RequestArgs args)
    {
        var name = args.String("sceneName");
        ThrowIfNameTaken(name, "A source already exists by that scene name.");
        var scene = Collection.AddScene(name);
        if (scene == 0)
        {
            throw new RequestFailure(EngineStatus.ResourceCreationFailed, "Failed to create the scene.");
        }

        return new JsonObject { ["sceneUuid"] = ObsObjects.Uuid(scene) };
    }

    private JsonNode? RemoveScene(RequestArgs args)
    {
        using var scene = args.Scene();
        if (!Collection.RemoveScene(scene.Handle))
        {
            throw new RequestFailure(EngineStatus.NotEnoughResources, "You cannot remove the last scene in the collection.");
        }

        return null;
    }

    private JsonNode? SetSceneName(RequestArgs args)
    {
        using var scene = args.Scene();
        var newName = args.String("newSceneName");
        ThrowIfNameTaken(newName, "A source already exists by that new scene name.");
        Obs.obs_source_set_name(scene, newName);
        return null;
    }

    /// <summary>Source names are unique in libobs (scenes and inputs share one namespace).</summary>
    private static void ThrowIfNameTaken(string name, string comment)
    {
        using var existing = new SourceRef(Obs.obs_get_source_by_name(name));
        if (!existing.IsNull)
        {
            throw new RequestFailure(EngineStatus.ResourceAlreadyExists, comment);
        }
    }
}
