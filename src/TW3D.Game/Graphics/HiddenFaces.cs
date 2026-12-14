using System;
using System.Collections.Generic;
using System.Numerics;

namespace TW3D.Graphics
{
    /// <summary>
    /// The faces of the blocks of a level that lie against a whole side of the cell of the block next to them, which covers
    /// them, so that no one sees them: the top of the ground under another cell of ground, the sides of two neighbouring
    /// cells of it. The blocks batched into one draw leave them out (see SceneRenderer.Batch): a cell of the
    /// earth under the road (g2o) has 648 of its 726 triangles on its top, most of which lie under the next cell.
    /// <para>
    /// The cell of a block is the cube of the grid's size around its origin, which a block shifted up or down
    /// (Units.ShiftStep) shifts with it. Its sides are numbered by the axis they face along and the way: 0 = -x, 1 = +x,
    /// 2 = -y, 3 = +y, 4 = -z, 5 = +z. A side of a block is whole when its triangles that lie on it, facing out of the
    /// cell, cover all of it; a face of a block on a side of its cell is hidden when the cell of another block lies against
    /// that side, square with it, and its whole side there faces it. Both are found once for each model, in its own
    /// coordinates (<see cref="SideOf"/>, <see cref="WholeSides"/>); the blocks only say where their cells are, in steps
    /// of a cell (<see cref="AddBlock"/>). Pure arithmetic, tested without a window.
    /// </para>
    /// </summary>
    public sealed class HiddenFaces
    {
        /// <summary>All six sides of a cell, as a mask.</summary>
        public const int AllSides = (1 << 6) - 1;

        //The corners of a face on a side lie in its plane to this part of a cell, and may stick out of its square by this
        //part of a cell; the triangles of a whole side cover all of its square but this part of it
        private const float PlaneTolerance = 1f / 1024f;
        private const float SquareTolerance = 0.01f;
        private const float Uncovered = 0.001f;
        private const int Several = -1;

        private readonly int half;
        //The whole sides of the blocks, by the place of the side (in steps, its plane along its axis and its middle across)
        //and the side: the block they belong to, or Several
        private readonly Dictionary<(int Plane, int U, int V, int Side), int> whole = new Dictionary<(int, int, int, int), int>();

        /// <param name="steps">The steps of a cell the places of the blocks are given in (an even number).</param>
        public HiddenFaces(int steps)
        {
            if (steps <= 0 || steps % 2 != 0)
                throw new ArgumentOutOfRangeException(nameof(steps), steps, "The steps of a cell must be an even number.");
            half = steps / 2;
        }

        /// <summary>A block stands with the middle of its cell at a place (in steps of a cell), with these of its sides whole (a mask of the sides).</summary>
        /// <param name="block">A number of the block, its own.</param>
        public void AddBlock(int block, int x, int y, int z, int wholeSides)
        {
            for (int side = 0; side < 6; side++)
            {
                if ((wholeSides & (1 << side)) == 0)
                    continue;
                var key = Place(x, y, z, side, side);
                whole[key] = whole.TryGetValue(key, out int owner) && owner != block ? Several : block;
            }
        }

        /// <summary>
        /// The sides of a block's cell that a whole side of the cell of another block next to it covers (a mask of the
        /// sides): the faces of the block on them are hidden.
        /// </summary>
        public int CoveredSides(int block, int x, int y, int z)
        {
            int covered = 0;
            for (int side = 0; side < 6; side++)
            {
                //The opposite side of the cell next to this one, facing it
                if (whole.TryGetValue(Place(x, y, z, side, side ^ 1), out int owner) && owner != block)
                    covered |= 1 << side;
            }
            return covered;
        }

        //A side of the cell with its middle at the place (in steps), and which way a whole side there faces
        private (int Plane, int U, int V, int Facing) Place(int x, int y, int z, int side, int facing)
        {
            int along = side % 2 == 0 ? -half : half;
            return (side / 2) switch
            {
                0 => (x + along, y, z, facing),
                1 => (y + along, z, x, facing),
                _ => (z + along, x, y, facing),
            };
        }

        /// <summary>
        /// The side of the cell around the origin (of the size given) a triangle lies on, facing out of the cell, within
        /// the square of the side; -1 for a triangle on none of them.
        /// </summary>
        /// <param name="normal">The normal of the face there: the sum of the normals at its corners will do.</param>
        public static int SideOf(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, float cell)
        {
            float half = cell / 2f;
            for (int axis = 0; axis < 3; axis++)
            {
                float plane = a[axis];
                if (MathF.Abs(MathF.Abs(plane) - half) > cell * PlaneTolerance
                    || MathF.Abs(b[axis] - plane) > cell * PlaneTolerance || MathF.Abs(c[axis] - plane) > cell * PlaneTolerance)
                    continue;
                //Facing out of the cell along the axis, not along the plane (a degenerate triangle) nor rounded off at an edge
                if (normal[axis] * MathF.Sign(plane) < 0.5f * normal.Length())
                    return -1;
                int u = (axis + 1) % 3, v = (axis + 2) % 3;
                float reach = half + cell * SquareTolerance;
                if (MathF.Abs(a[u]) > reach || MathF.Abs(b[u]) > reach || MathF.Abs(c[u]) > reach
                    || MathF.Abs(a[v]) > reach || MathF.Abs(b[v]) > reach || MathF.Abs(c[v]) > reach)
                    return -1;
                return axis * 2 + (plane > 0f ? 1 : 0);
            }
            return -1;
        }

        /// <summary>
        /// The whole sides of a block (a mask of the sides), from its triangles (their corners, three a triangle, and the
        /// normals at them) in the coordinates of the cell around the origin (of the size given).
        /// </summary>
        public static int WholeSides(IReadOnlyList<Vector3> corners, IReadOnlyList<Vector3> normals, float cell)
        {
            Span<float> covered = stackalloc float[6];
            covered.Clear();
            for (int i = 0; i + 2 < corners.Count; i += 3)
            {
                int side = SideOf(corners[i], corners[i + 1], corners[i + 2], normals[i] + normals[i + 1] + normals[i + 2], cell);
                if (side >= 0)
                    covered[side] += Vector3.Cross(corners[i + 1] - corners[i], corners[i + 2] - corners[i]).Length() / 2f;
            }
            int whole = 0;
            for (int side = 0; side < 6; side++)
            {
                if (covered[side] >= cell * cell * (1f - Uncovered))
                    whole |= 1 << side;
            }
            return whole;
        }
    }
}
