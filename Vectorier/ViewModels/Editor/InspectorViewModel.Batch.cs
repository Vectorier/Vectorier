using System;
using System.Collections.Generic;
using System.Linq;
using Vectorier.Models.Scene;

namespace Vectorier.ViewModels.Editor;

public sealed partial class InspectorViewModel
{
    private SceneElement[] _editTargets = Array.Empty<SceneElement>();

    private void EditSelected<T>(IEnumerable<T> targets, Action<T> edit) where T : SceneElement
    {
        var elements = targets.ToArray();
        if (elements.Length == 0)
            return;
        if (elements.Length == 1)
        {
            edit(elements[0]);
            return;
        }

        Editor.BeginGesture();
        try
        {
            foreach (var element in elements)
                edit(element);
        }
        finally
        {
            Editor.EndGesture();
        }
    }

    public ImageType ImageType
    {
        get => (Target as ImageElement)?.ImageType ?? default;
        set { EditSelected(_editTargets.OfType<ImageElement>(), t => t.ImageType = value); }
    }

    public ImageDepth Depth
    {
        get => (Target as ImageElement)?.Depth ?? default;
        set { EditSelected(_editTargets.OfType<ImageElement>(), t => t.Depth = value); }
    }

    public double Skew
    {
        get => (Target as ImageElement)?.Skew ?? default;
        set
        {
            if (Target is ImageElement && double.IsFinite(value) && !SameDisplayedNumber(value, Skew))
                EditSelected(_editTargets.OfType<ImageElement>(), t => t.Skew = value);
        }
    }

    public bool FlipX
    {
        get => (Target as ImageElement)?.FlipX ?? default;
        set { EditSelected(_editTargets.OfType<ImageElement>(), t => t.FlipX = value); }
    }

    public bool FlipY
    {
        get => (Target as ImageElement)?.FlipY ?? default;
        set { EditSelected(_editTargets.OfType<ImageElement>(), t => t.FlipY = value); }
    }

    public string ContentXml
    {
        get => (Target as TriggerElement)?.ContentXml ?? string.Empty;
        set { if (value != null) EditSelected(_editTargets.OfType<TriggerElement>(), t => t.ContentXml = value); }
    }

    public string AreaType
    {
        get => (Target as AreaElement)?.AreaType ?? string.Empty;
        set { if (value != null) EditSelected(_editTargets.OfType<AreaElement>(), t => t.AreaType = value); }
    }

    public int Distance
    {
        get => (Target as AreaElement)?.Distance ?? default;
        set { EditSelected(_editTargets.OfType<AreaElement>().Where(t => t.AreaType == "Catch"), t => t.Distance = value); }
    }

    public string ItemName
    {
        get => (Target as AreaElement)?.ItemName ?? string.Empty;
        set { if (value != null) EditSelected(_editTargets.OfType<AreaElement>().Where(t => t.IsTrick), t => t.ItemName = value); }
    }

    public int AreaScore
    {
        get => (Target as AreaElement)?.Score ?? default;
        set { EditSelected(_editTargets.OfType<AreaElement>().Where(t => t.IsTrick), t => t.Score = value); }
    }

    public string Key
    {
        get => (Target as AreaElement)?.Key ?? string.Empty;
        set { if (value != null) EditSelected(_editTargets.OfType<AreaElement>().Where(t => t.AreaType == "Help"), t => t.Key = value); }
    }

    public string Description
    {
        get => (Target as AreaElement)?.Description ?? string.Empty;
        set { if (value != null) EditSelected(_editTargets.OfType<AreaElement>().Where(t => t.AreaType == "Help"), t => t.Description = value); }
    }

    public int TrapezoidType
    {
        get => (Target as TrapezoidElement)?.TrapezoidType ?? default;
        set { EditSelected(_editTargets.OfType<TrapezoidElement>(), t => t.TrapezoidType = value); }
    }

    public string MoveName
    {
        get => (Target as SpawnElement)?.MoveName ?? string.Empty;
        set { if (value != null) EditSelected(_editTargets.OfType<SpawnElement>(), t => t.MoveName = value); }
    }

    public int StartFrame
    {
        get => (Target as SpawnElement)?.StartFrame ?? default;
        set { EditSelected(_editTargets.OfType<SpawnElement>(), t => t.StartFrame = value); }
    }

    public bool Reverse
    {
        get => (Target as SpawnElement)?.Reverse ?? default;
        set { EditSelected(_editTargets.OfType<SpawnElement>(), t => t.Reverse = value); }
    }

    public ModelType ModelType
    {
        get => (Target as ModelElement)?.ModelType ?? default;
        set { EditSelected(_editTargets.OfType<ModelElement>(), t => t.ModelType = value); }
    }

    public int LifeTime
    {
        get => (Target as ModelElement)?.LifeTime ?? default;
        set { EditSelected(_editTargets.OfType<ModelElement>(), t => t.LifeTime = value); }
    }

    public ItemType ItemType
    {
        get => (Target as ItemElement)?.ItemType ?? default;
        set { EditSelected(_editTargets.OfType<ItemElement>(), t => t.ItemType = value); }
    }

    public int ItemScore
    {
        get => (Target as ItemElement)?.Score ?? default;
        set { EditSelected(_editTargets.OfType<ItemElement>(), t => t.Score = value); }
    }

    public double Radius
    {
        get => (Target as ItemElement)?.Radius ?? default;
        set
        {
            if (Target is ItemElement && double.IsFinite(value) && !SameDisplayedNumber(value, Radius))
                EditSelected(_editTargets.OfType<ItemElement>(), t => t.Radius = value);
        }
    }

    public int GroupId
    {
        get => (Target as ItemElement)?.GroupId ?? default;
        set { EditSelected(_editTargets.OfType<ItemElement>(), t => t.GroupId = value); }
    }

    public int AnimationType
    {
        get => (Target as AnimationElement)?.AnimationType ?? default;
        set { EditSelected(_editTargets.OfType<AnimationElement>(), t => t.AnimationType = value); }
    }

    public double AccelerationX
    {
        get => (Target as AnimationElement)?.AccelerationX ?? default;
        set
        {
            if (Target is AnimationElement && double.IsFinite(value) && !SameDisplayedNumber(value, AccelerationX, 4))
                EditSelected(_editTargets.OfType<AnimationElement>(), t => t.AccelerationX = value);
        }
    }

    public double AccelerationUp
    {
        get => (Target as AnimationElement)?.AccelerationUp ?? default;
        set
        {
            if (Target is AnimationElement && double.IsFinite(value) && !SameDisplayedNumber(value, AccelerationUp, 4))
                EditSelected(_editTargets.OfType<AnimationElement>(), t => t.AccelerationUp = value);
        }
    }

    public double Time
    {
        get => (Target as AnimationElement)?.Time ?? default;
        set
        {
            if (Target is AnimationElement && double.IsFinite(value) && !SameDisplayedNumber(value, Time))
                EditSelected(_editTargets.OfType<AnimationElement>(), t => t.Time = value);
        }
    }

    public int ParticleType
    {
        get => (Target as ParticleElement)?.ParticleType ?? default;
        set { EditSelected(_editTargets.OfType<ParticleElement>(), t => t.ParticleType = value); }
    }

    public int Frame
    {
        get => (Target as ParticleElement)?.Frame ?? default;
        set { EditSelected(_editTargets.OfType<ParticleElement>(), t => t.Frame = value); }
    }
}
