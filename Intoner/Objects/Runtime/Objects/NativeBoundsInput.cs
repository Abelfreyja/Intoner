using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Intoner.Objects.Interop;
using System.Numerics;
using System.Runtime.InteropServices;
using AxisAlignedBounds = FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds;
using SceneBgObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.BgObject;

namespace Intoner.Objects.Runtime;

internal enum NativeBoundsChange
{
    None,
    Geometry,
    Resource,
}

[StructLayout(LayoutKind.Auto)]
internal struct NativeBoundsInput
{
    private nint _graphics;
    private nint _model;
    private Vector3 _position;
    private Quaternion _rotation;
    private Vector3 _scale;
    private Vector3 _min;
    private Vector3 _max;

    public bool ObserveTransform(in Transform transform)
        => UpdateTransform(transform.Translation, transform.Rotation, transform.Scale);

    public unsafe bool TryObserve(SceneBgObject* graphics, out NativeBoundsChange change)
    {
        AxisAlignedBounds* bounds = BgObjectSceneInterop.GetModelBounds(graphics);

        if (bounds == null)
        {
            change = _graphics == 0 ? NativeBoundsChange.None : NativeBoundsChange.Resource;

            if (change == NativeBoundsChange.Resource)
                this = default;

            return false;
        }

        nint model = (nint)graphics->ModelResourceHandle;
        bool moved = UpdateTransform(graphics->Position, graphics->Rotation, graphics->Scale);

        if (_graphics != (nint)graphics || _model != model)
        {
            _graphics = (nint)graphics;
            _model = model;
            change = NativeBoundsChange.Resource;
        }
        else if (moved || _min != (Vector3)bounds->Min || _max != (Vector3)bounds->Max)
        {
            change = NativeBoundsChange.Geometry;
        }
        else
        {
            change = NativeBoundsChange.None;
            return true;
        }

        _min = bounds->Min;
        _max = bounds->Max;
        return true;
    }

    private bool UpdateTransform(Vector3 position, Quaternion rotation, Vector3 scale)
    {
        if (_position == position && _rotation == rotation && _scale == scale)
            return false;

        _position = position;
        _rotation = rotation;
        _scale = scale;
        return true;
    }
}
