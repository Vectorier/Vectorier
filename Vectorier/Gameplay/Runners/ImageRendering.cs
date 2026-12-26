#nullable disable warnings
using System;
using System.Numerics;
using Vectorier.Gameplay.Rl;

namespace Vectorier.Gameplay.Runners;

public class ImageRendering : IDrawable
{
    public float Z { get; set; }

    public IParent Parent;

    public Vector2 LocalPosition;

    public Vector2 WorldPosition
    {
        get
        {
            if (Parent == null)
            {
                return LocalPosition;
            }
            return Parent.WorldPosition + (LocalPosition * Parent.WorldScale);
        }
    }

    public Vector2 LocalScale = Vector2.One;

    public Vector2 WorldScale
    {
        get
        {
            if (Parent == null)
            {
                return LocalScale;
            }
            return LocalScale * Parent.WorldScale;
        }
    }

    public Vectorier.Gameplay.Rl.Rectangle SourceRectangle;

    public string Name;

    public float? Width;

    public float? Height;

    public Color Color;

    public Matrix? Matrix;

    public Texture2D Texture;

    public bool CanDraw = false;

    public Vector2 Pivot = Vector2.Zero;

    public ImageRendering(string name, float x = 0, float y = 0, float? width = null, float? height = null, Matrix? matrix = null, Color color = default, Vector2? pivot = null)
    {
        if (color == default)
        {
            color = Color.White;
        }

        Name = name;
        Width = width;
        Height = height;

        LocalPosition = new Vector2(x, y);

        Color = color;

        Matrix = matrix;

        if (pivot != null)
        {
            Pivot = pivot.Value;
        }
    }

    public void GenerateContent()
    {
        Texture = ResourceManager.GetTexture(Name);
        SourceRectangle = new Rectangle(0, 0, Texture.Width, Texture.Height);

        if (Width == null)
        {
            Width = Texture.Width;
        }
        if (Height == null)
        {
            Height = Texture.Height;
        }

        CanDraw = true;

        GlobalObjects.AddDrawable(this);
    }

    public void Draw()
    {
        if (!CanDraw ||
            (Parent != null && Parent is Runner runner && !runner.IsEnabled) ||
            !VectorGame.Instance.ImagesVisible)
        {
            return;
        }

        if (Matrix != null)
        {
            // Culled with its real (transformed) corners inside DrawTextureAffine: the plain rectangle below
            // ignores the matrix (rotation, skew, flip).
            DrawTextureAffine(Texture, WorldPosition, WorldScale, Matrix.Value, Color, Pivot);
            return;
        }

        Rectangle renderRect = GetRenderRectangle();

        if (!IsRectangleVisible(renderRect))
        {
            return;
        }

        var start = renderRect.Origin;
        DrawAligned(Texture, SourceRectangle, start, start + renderRect.Size, false, Color);
    }

    static void DrawAligned(Texture2D texture, Rl.Rectangle source, Vector2 start, Vector2 end, bool swapAxes, Color tint)
    {
        if (Raylib.Context is not { } context || texture.Image is not { } image || tint.A == 0)
            return;

        if (swapAxes)
        {
            start = new Vector2(start.Y, start.X);
            end = new Vector2(end.Y, end.X);
        }

        if (source.Width < 0) (start.X, end.X) = (end.X, start.X);
        if (source.Height < 0) (start.Y, end.Y) = (end.Y, start.Y);
        var src = new Avalonia.Rect(Math.Min(source.X, source.X + source.Width), Math.Min(source.Y, source.Y + source.Height),
            Math.Abs(source.Width), Math.Abs(source.Height));
        if (src.Width == 0 || src.Height == 0 || start.X == end.X || start.Y == end.Y)
            return;

        // Keep shared edges in world coordinates so both tiles round to the same pixel.
        int x = end.X < start.X ? -1 : 1;
        int y = end.Y < start.Y ? -1 : 1;
        var dest = new Avalonia.Rect(start.X * x, start.Y * y, Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
        var axes = swapAxes ? new Avalonia.Matrix(0, x, y, 0, 0, 0) : Avalonia.Matrix.CreateScale(x, y);
        using var edges = context.PushRenderOptions(new Avalonia.Media.RenderOptions { EdgeMode = Avalonia.Media.EdgeMode.Aliased });
        using var transform = context.PushTransform(axes);
        Raylib.DrawImage(image, src, dest, tint);
    }

    public Rectangle GetRenderRectangle()
    {

        float width = Width.GetValueOrDefault(Texture.Width) * WorldScale.X;
        float height = Height.GetValueOrDefault(Texture.Height) * WorldScale.Y;

        Vector2 localPivot = new Vector2(
            Pivot.X * width,
            Pivot.Y * height
        );

        return new Rectangle(
            WorldPosition.X - localPivot.X,
            WorldPosition.Y - localPivot.Y,
            width,
            height
        );
    }

    public static bool IsRectangleVisible(Rectangle rect)
    {
        return Raylib.CheckCollisionRecs(rect, VectorGame.Instance.CameraRectangle);
    }

    /// <summary>True when the bounding box of the four drawn corners overlaps the camera's view.</summary>
    public static bool IsQuadVisible(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3)
    {
        var view = VectorGame.Instance.CameraRectangle;
        float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
        return maxX >= view.MinX && minX <= view.MaxX && maxY >= view.MinY && minY <= view.MaxY;
    }

    static void DrawTextureAffine(Texture2D texture,
        Vector2 worldPosition,
        Vector2 worldScale,
        Matrix matrix,
        Color tint,
        Vector2 pivot)
    {
        // Quarter turns can leave a little float noise on the otherwise straight edges.
        const float epsilon = 1e-6f;
        bool straight = MathF.Abs(matrix.B) <= MathF.Abs(matrix.A) * epsilon && MathF.Abs(matrix.C) <= MathF.Abs(matrix.D) * epsilon;
        bool swapped = MathF.Abs(matrix.A) <= MathF.Abs(matrix.B) * epsilon && MathF.Abs(matrix.D) <= MathF.Abs(matrix.C) * epsilon;
        if (straight) matrix.B = matrix.C = 0;
        else if (swapped) matrix.A = matrix.D = 0;

        Vector2 p0 = matrix.TransformPoint(-pivot.X, -pivot.Y);
        Vector2 p1 = matrix.TransformPoint(1 - pivot.X, -pivot.Y);
        Vector2 p2 = matrix.TransformPoint(1 - pivot.X, 1 - pivot.Y);
        Vector2 p3 = matrix.TransformPoint(-pivot.X, 1 - pivot.Y);

        p0 *= worldScale;
        p1 *= worldScale;
        p2 *= worldScale;
        p3 *= worldScale;

        p0 += worldPosition;
        p1 += worldPosition;
        p2 += worldPosition;
        p3 += worldPosition;

        // Off camera (corners as actually drawn, rotation and skew included): nothing to draw.
        if (!IsQuadVisible(p0, p1, p2, p3))
        {
            return;
        }


        if (straight || swapped)
        {
            DrawAligned(texture, new Rl.Rectangle(0, 0, texture.Width, texture.Height), p0, p2, swapped, tint);
            return;
        }

        Rlgl.SetTexture(texture.Id);
        Rlgl.Begin(DrawMode.Quads);

        Rlgl.Color4ub(tint.R, tint.G, tint.B, tint.A);

        Rlgl.TexCoord2f(0, 0);
        Rlgl.Vertex2f(p0.X, p0.Y);

        Rlgl.TexCoord2f(1, 0);
        Rlgl.Vertex2f(p1.X, p1.Y);

        Rlgl.TexCoord2f(1, 1);
        Rlgl.Vertex2f(p2.X, p2.Y);

        Rlgl.TexCoord2f(0, 1);
        Rlgl.Vertex2f(p3.X, p3.Y);

        Rlgl.End();
        Rlgl.SetTexture(0);
    }
}
