#nullable disable warnings
using System;
using System.Numerics;
using Vectorier.Gameplay.Rl;
using Vectorier.Gameplay.Runners.Animation;
using Vectorier.Gameplay.Utilities;

namespace Vectorier.Gameplay.Runners;

public class VisualRunner : Runner
{
    public int Type;

    public int Depth;

    public static int SortingOrder;

    public int Order;

    public bool IsVanishing => Type == 2;

    public bool IsAnimation;

    public float Width;

    public float Height;

    public float DefaultWidth;

    public float DefaultHeight;

    public Color Color;

    public Color DefaultColor;

    public Matrix? Matrix;
    private float _dynamicAngle;

    public ImageRendering Image;

    public AnimationSprite Animation;

    public VisualRunner(string className, float x, float y, float width, float height, int type, int depth, Matrix? matrix = null, Color color = default) : base(x, y)
    {
        Name = className;

        TypeClass = RunnerType.Visual;

        Type = type;
        Depth = depth;

        Order = SortingOrder;
        SortingOrder++;

        Z = Order * -0.0001f - 1;

        Width = width;
        Height = height;
        DefaultWidth = width;
        DefaultHeight = height;

        Color = color;
        DefaultColor = color;

        Matrix = matrix;




        IsAnimation = ResourceManager.FileExists(VectorPaths.AnimatedTextures + "/" + Name, out string path, ".plist", ".json");
    }

    public override void InitRunner(Vector2 point)
    {
        base.InitRunner(point);

        if (Depth == 1)
        {
            Z += 3;
        }
        if (Depth == 0)
        {
            Z -= 3;
        }
    }

    public void Init()
    {
        if (IsAnimation)
        {
            Animation = new AnimationSprite(Name, Width, Height)
            {
                Parent = this,
                Iterations = -1,
                FPS = 20,
                Matrix = Matrix,
                Z = Z
            };
            Animation.Play();
            return;
        }

        Image = new ImageRendering(Name, 0, 0, Width, Height, Matrix, Color)
        {
            Parent = this,
            Z = Z
        };
        Image.GenerateContent();
    }

    public override void Reset()
    {
        base.Reset();
        _dynamicAngle = 0;
        UpdateRotation();
    }

    public override void TransformRotate(float angle)
    {
        _dynamicAngle += angle;
        UpdateRotation();
    }

    private void UpdateRotation()
    {
        var matrix = Matrix;
        if (_dynamicAngle != 0)
        {
            var basis = matrix ?? Gameplay.Matrix.Scale(
                Image?.Width ?? (Width > 0 ? Width : Animation?.Atlas?.Texture.Width ?? Width),
                Image?.Height ?? (Height > 0 ? Height : Animation?.Atlas?.Texture.Height ?? Height));
            var rotated = Gameplay.Matrix.Rotation(_dynamicAngle * MathF.PI / 180) * basis;
            rotated.Tx = basis.Tx;
            rotated.Ty = basis.Ty;
            matrix = rotated;
        }
        if (Image != null)
            Image.Matrix = matrix;
        if (Animation != null)
            Animation.Matrix = matrix;
    }

    public override void TransformColor(Vectorier.Gameplay.Rl.Color delta)
    {

        Color.Add(delta);
        UpdateColor();
    }

    public override void TransformColorEnd(Vectorier.Gameplay.Rl.Color color)
    {
        Color = color;
        UpdateColor();
    }

    public void UpdateColor()
    {
        if (Color.R < 0f)
        {
            return;
        }
        if (Image != null)
        {
            Image.Color = Color;
        }
    }
}
