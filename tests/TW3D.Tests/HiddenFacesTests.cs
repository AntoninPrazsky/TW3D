using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using TW3D.Graphics;
using Xunit;

namespace TW3D.Tests
{
    /// <summary>
    /// The faces of the blocks batched into one draw that lie against a whole side of a cell of another block
    /// (Graphics/HiddenFaces), and the random value of a cell carried by their vertices (SurfaceNoise.Seed).
    /// </summary>
    public class HiddenFacesTests
    {
        private const float Cell = 2.25f;
        private const int Steps = 18;

        [Fact]
        public void TheTopOfAGroundCellUnderAnotherIsHidden()
        {
            //The top of the lower cell in many triangles, as a ground divided into a grid has it
            var faces = new HiddenFaces(Steps);
            var lower = new Block(0, (0, 0, 0), Box(Vector3.One, topSteps: 6));
            var upper = new Block(1, (0, Steps, 0), Box(Vector3.One));
            Add(faces, lower, upper);

            Assert.Equal(HiddenFaces.AllSides, Whole(lower));
            Assert.All(lower.Triangles, t => Assert.Equal(t.Normal.Y > 0f, Hidden(faces, lower, t)));
            Assert.All(upper.Triangles, t => Assert.Equal(t.Normal.Y < 0f, Hidden(faces, upper, t)));
        }

        [Fact]
        public void TheSidesOfNeighboursInARowOrInTheNextLayerAreHidden()
        {
            var faces = new HiddenFaces(Steps);
            var left = new Block(0, (0, 0, 0), Box(Vector3.One));
            var right = new Block(1, (Steps, 0, 0), Box(Vector3.One));
            var behind = new Block(2, (0, 0, -Steps), Box(Vector3.One));
            Add(faces, left, right, behind);

            Assert.All(left.Triangles, t => Assert.Equal(t.Normal.X > 0f || t.Normal.Z < 0f, Hidden(faces, left, t)));
            Assert.All(right.Triangles, t => Assert.Equal(t.Normal.X < 0f, Hidden(faces, right, t)));
            Assert.All(behind.Triangles, t => Assert.Equal(t.Normal.Z > 0f, Hidden(faces, behind, t)));
        }

        [Fact]
        public void APartOfASideHidesNothing()
        {
            //Ground lower than a cell (a1go under a flat road) beside a whole cell: the side of the whole cell shows above it
            var faces = new HiddenFaces(Steps);
            var whole = new Block(0, (0, 0, 0), Box(Vector3.One));
            var low = new Block(1, (Steps, 0, 0), Box(new Vector3(1f, 0.6f, 1f)));
            Add(faces, whole, low);

            Assert.DoesNotContain(whole.Triangles, t => Hidden(faces, whole, t));
            //The side of the low ground lies against the whole side of the cell beside it
            Assert.All(low.Triangles, t => Assert.Equal(t.Normal.X < 0f, Hidden(faces, low, t)));
        }

        [Fact]
        public void AFaceTurnedIntoItsOwnCellIsNotHidden()
        {
            //A square on the top of the cell seen from both sides, under a whole cell
            var faces = new HiddenFaces(Steps);
            List<Triangle> top = Box(Vector3.One).Where(t => t.Normal.Y > 0f).ToList();
            var square = new Block(0, (0, 0, 0), top.Concat(top.Select(t => new Triangle(t.A, t.C, t.B, -t.Normal))).ToList());
            var upper = new Block(1, (0, Steps, 0), Box(Vector3.One));
            Add(faces, square, upper);

            Assert.All(square.Triangles, t => Assert.Equal(t.Normal.Y > 0f, Hidden(faces, square, t)));
            //Its top is whole, though the cell has no other side
            Assert.Equal(1 << 3, Whole(square));
        }

        [Fact]
        public void BlocksShiftedAlikeHideTheirFacesAndOthersDoNot()
        {
            //A column shifted up a ninth of a cell (Units.ShiftStep), beside a block on the grid
            var faces = new HiddenFaces(Steps);
            var lower = new Block(0, (0, Steps / 9, 0), Box(Vector3.One));
            var upper = new Block(1, (0, Steps + Steps / 9, 0), Box(Vector3.One));
            var beside = new Block(2, (Steps, 0, 0), Box(Vector3.One));
            Add(faces, lower, upper, beside);

            Assert.All(lower.Triangles, t => Assert.Equal(t.Normal.Y > 0f, Hidden(faces, lower, t)));
            Assert.All(upper.Triangles, t => Assert.Equal(t.Normal.Y < 0f, Hidden(faces, upper, t)));
            Assert.DoesNotContain(beside.Triangles, t => Hidden(faces, beside, t));
        }

        [Fact]
        public void ABlockOffItsCellHasNoWholeSide()
        {
            //Half a cell along x from its origin
            var faces = new HiddenFaces(Steps);
            var lower = new Block(0, (0, 0, 0), Box(Vector3.One));
            var off = new Block(1, (0, Steps, 0), Box(Vector3.One).Select(t => t.Moved(new Vector3(Cell / 2f, 0f, 0f))).ToList());
            Add(faces, lower, off);

            Assert.Equal(0, Whole(off));
            Assert.DoesNotContain(lower.Triangles, t => Hidden(faces, lower, t));
            Assert.DoesNotContain(off.Triangles, t => Hidden(faces, off, t));
        }

        [Fact]
        public void ATriangleOnASideIsFoundThere()
        {
            float half = Cell / 2f;
            //The top, slightly off its plane and to its square, and the bottom of the cell
            Assert.Equal(3, HiddenFaces.SideOf(new Vector3(-half, half, -half), new Vector3(half * 1.01f, half * 1.0005f, half),
                new Vector3(half, half, -half), Vector3.UnitY, Cell));
            Assert.Equal(2, HiddenFaces.SideOf(new Vector3(-half, -half, -half), new Vector3(half, -half, -half),
                new Vector3(half, -half, half), -Vector3.UnitY, Cell));
            //Inside the cell, out of the square of the side, and turned along the side
            Assert.Equal(-1, HiddenFaces.SideOf(new Vector3(-half, 0f, -half), new Vector3(half, 0f, -half),
                new Vector3(half, 0f, half), Vector3.UnitY, Cell));
            Assert.Equal(-1, HiddenFaces.SideOf(new Vector3(-half, half, -half), new Vector3(Cell, half, -half),
                new Vector3(half, half, half), Vector3.UnitY, Cell));
            Assert.Equal(-1, HiddenFaces.SideOf(new Vector3(-half, half, -half), new Vector3(half, half, -half),
                new Vector3(half, half, half), Vector3.UnitX, Cell));
        }

        [Fact]
        public void TheSeedOfACellIsItsCornerAtTheCornerAndJoinsTheNextCell()
        {
            Assert.Equal(SurfaceNoise.CornerSeed(3, -2, 5), SurfaceNoise.Seed(3, -2, 5, -0.5f, -0.5f, -0.5f), 6);
            Assert.Equal(SurfaceNoise.CornerSeed(4, -1, 6), SurfaceNoise.Seed(3, -2, 5, 0.5f, 0.5f, 0.5f), 6);
            //Across the side between the cell and the next one along x, along y and along z
            foreach ((float u, float v) in new[] { (-0.3f, 0.1f), (0.2f, -0.45f), (0f, 0f) })
            {
                Assert.Equal(SurfaceNoise.Seed(3, -2, 5, 0.5f, u, v), SurfaceNoise.Seed(4, -2, 5, -0.5f, u, v), 6);
                Assert.Equal(SurfaceNoise.Seed(3, -2, 5, u, 0.5f, v), SurfaceNoise.Seed(3, -1, 5, u, -0.5f, v), 6);
                Assert.Equal(SurfaceNoise.Seed(3, -2, 5, u, v, 0.5f), SurfaceNoise.Seed(3, -2, 6, u, v, -0.5f), 6);
            }
        }

        private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C, Vector3 Normal)
        {
            public Triangle Moved(Vector3 by) => new Triangle(A + by, B + by, C + by, Normal);
        }

        /// <summary>A block: its number, the middle of its cell (in steps of a cell) and its triangles in the coordinates of the middle.</summary>
        private sealed record Block(int Number, (int X, int Y, int Z) At, List<Triangle> Triangles);

        private static int Whole(Block block)
        {
            return HiddenFaces.WholeSides(block.Triangles.SelectMany(t => new[] { t.A, t.B, t.C }).ToList(),
                block.Triangles.SelectMany(t => new[] { t.Normal, t.Normal, t.Normal }).ToList(), Cell);
        }

        private static void Add(HiddenFaces faces, params Block[] blocks)
        {
            foreach (Block block in blocks)
                faces.AddBlock(block.Number, block.At.X, block.At.Y, block.At.Z, Whole(block));
        }

        private static bool Hidden(HiddenFaces faces, Block block, Triangle t)
        {
            int side = HiddenFaces.SideOf(t.A, t.B, t.C, t.Normal * 3f, Cell);
            return side >= 0 && (faces.CoveredSides(block.Number, block.At.X, block.At.Y, block.At.Z) & (1 << side)) != 0;
        }

        /// <summary>
        /// A box in the cell around the origin of a size (in cells), from the bottom of the cell up and centred on it
        /// across; its top in steps × steps squares.
        /// </summary>
        private static List<Triangle> Box(Vector3 size, int topSteps = 1)
        {
            Vector3 min = -new Vector3(0.5f, 0.5f, 0.5f) * Cell;
            Vector3 max = min + size * Cell;
            var triangles = new List<Triangle>();
            for (int axis = 0; axis < 3; axis++)
            {
                foreach (int facing in new[] { -1, 1 })
                {
                    int steps = axis == 1 && facing > 0 ? topSteps : 1;
                    int u = (axis + 1) % 3, v = (axis + 2) % 3;
                    Vector3 normal = Vector3.Zero;
                    normal[axis] = facing;
                    for (int i = 0; i < steps; i++)
                    {
                        for (int j = 0; j < steps; j++)
                        {
                            Vector3 Corner(int di, int dj)
                            {
                                Vector3 p = Vector3.Zero;
                                p[axis] = facing > 0 ? max[axis] : min[axis];
                                p[u] = min[u] + (max[u] - min[u]) * (i + di) / steps;
                                p[v] = min[v] + (max[v] - min[v]) * (j + dj) / steps;
                                return p;
                            }
                            triangles.Add(new Triangle(Corner(0, 0), Corner(1, 0), Corner(1, 1), normal));
                            triangles.Add(new Triangle(Corner(0, 0), Corner(1, 1), Corner(0, 1), normal));
                        }
                    }
                }
            }
            return triangles;
        }
    }
}
