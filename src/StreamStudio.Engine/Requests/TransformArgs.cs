using StreamStudio.Engine.Contracts.Ipc;
using StreamStudio.Engine.Interop;

namespace StreamStudio.Engine.Requests;

/// <summary>
/// The fields of an obs-websocket <c>sceneItemTransform</c>, applied onto a transform and crop with obs-websocket's
/// ranges and messages. Fields that aren't given keep their current values.
/// </summary>
internal static class TransformArgs
{
    public static void Apply(RequestArgs t, ref ObsTransformInfo info, ref ObsSceneItemCrop crop, float sourceWidth, float sourceHeight, out bool transformChanged, out bool cropChanged)
    {
        transformChanged = false;
        cropChanged = false;

        if (t.Contains("positionX"))
        {
            info.Pos.X = (float)t.Number("positionX", -90001, 90001);
            transformChanged = true;
        }

        if (t.Contains("positionY"))
        {
            info.Pos.Y = (float)t.Number("positionY", -90001, 90001);
            transformChanged = true;
        }

        if (t.Contains("rotation"))
        {
            info.Rot = (float)t.Number("rotation", -360, 360);
            transformChanged = true;
        }

        if (t.Contains("scaleX"))
        {
            var scaleX = (float)t.Number("scaleX", double.MinValue, double.MaxValue);
            var width = scaleX * sourceWidth;
            if (!(width > -90001.0 && width < 90001.0))
            {
                throw new RequestFailure(EngineStatus.RequestFieldOutOfRange, "The field `scaleX` is too small or large for the current source resolution.");
            }

            info.Scale.X = scaleX;
            transformChanged = true;
        }

        if (t.Contains("scaleY"))
        {
            var scaleY = (float)t.Number("scaleY", -90001, 90001);
            var height = scaleY * sourceHeight;
            if (!(height > -90001.0 && height < 90001.0))
            {
                throw new RequestFailure(EngineStatus.RequestFieldOutOfRange, "The field `scaleY` is too small or large for the current source resolution.");
            }

            info.Scale.Y = scaleY;
            transformChanged = true;
        }

        if (t.Contains("alignment"))
        {
            info.Alignment = (uint)t.Number("alignment", 0, uint.MaxValue);
            transformChanged = true;
        }

        if (t.Contains("boundsType"))
        {
            if (!ObsNames.TryParseBounds(t.String("boundsType"), out var boundsType))
            {
                throw new RequestFailure(EngineStatus.InvalidRequestField, "The field `boundsType` has an invalid value.");
            }

            info.BoundsType = boundsType;
            transformChanged = true;
        }

        if (t.Contains("boundsAlignment"))
        {
            info.BoundsAlignment = (uint)t.Number("boundsAlignment", 0, uint.MaxValue);
            transformChanged = true;
        }

        if (t.Contains("boundsWidth"))
        {
            info.Bounds.X = (float)t.Number("boundsWidth", 1, 90001);
            transformChanged = true;
        }

        if (t.Contains("boundsHeight"))
        {
            info.Bounds.Y = (float)t.Number("boundsHeight", 1, 90001);
            transformChanged = true;
        }

        if (t.Contains("cropLeft"))
        {
            crop.Left = (int)t.Number("cropLeft", 0, 100000);
            cropChanged = true;
        }

        if (t.Contains("cropRight"))
        {
            crop.Right = (int)t.Number("cropRight", 0, 100000);
            cropChanged = true;
        }

        if (t.Contains("cropTop"))
        {
            crop.Top = (int)t.Number("cropTop", 0, 100000);
            cropChanged = true;
        }

        if (t.Contains("cropBottom"))
        {
            crop.Bottom = (int)t.Number("cropBottom", 0, 100000);
            cropChanged = true;
        }

        if (t.Contains("cropToBounds"))
        {
            info.CropToBounds = t.Bool("cropToBounds") ? (byte)1 : (byte)0;
            transformChanged = true;
        }
    }
}
