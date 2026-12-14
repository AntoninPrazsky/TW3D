using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using NumericsVector3 = System.Numerics.Vector3;

namespace TW3D.Graphics
{
    public sealed partial class SceneRenderer
    {
        //The models are batched in pieces this many cells long, each cell across the level (a layer) by itself, so that the
        //camera and the sun still leave out the pieces they do not see, and the depth of a piece is that of its layer (the
        //deep shadow map is drawn while the camera sees the deeper layers, see DrawShadowMap)
        private const int BatchCells = 8;
        //The most vertices of a part of a piece: its indices have 16 bits
        private const int BatchVertices = ushort.MaxValue + 1;
        //A matrix stands square when each of its axes lies along an axis of the world, within this part of its length
        private const float SquareTolerance = 0.0001f;
        //The places of the cells of the blocks are found to this part of a cell (see HiddenFaces): a shift of a block, a
        //ninth of a cell (Units.ShiftStep), in 256 steps
        private const int CellSteps = 9 * 256;

        //The batches made, by their handles; the buffers of their pieces, freed with the renderer
        private readonly Dictionary<ModelBatch, List<DrawItem>> batches = new Dictionary<ModelBatch, List<DrawItem>>();
        private readonly List<GraphicsResource> batchBuffers = new List<GraphicsResource>();
        //The parts of a model that are not batched (see IsBatchable) with its lamps, by the model; null where it has none
        private readonly Dictionary<ModelData, ModelData> unbatched = new Dictionary<ModelData, ModelData>();
        //The vertices of a model can be read (see HasPlainVertices), by their declaration
        private readonly Dictionary<VertexDeclaration, bool> plainVertices = new Dictionary<VertexDeclaration, bool>();

        /// <summary>
        /// Models that never move batched into few draws by <see cref="Batch"/>: added to a frame by
        /// <see cref="Add(ModelBatch, Matrix)"/>, freed with the renderer.
        /// </summary>
        public sealed class ModelBatch
        {
            internal ModelBatch()
            {
            }
        }

        /// <summary>
        /// A vertex of a batched part (see <see cref="Batch"/>): where it is and its normal in the coordinates of the level, its
        /// position in cells from the middle of its block's cell and the random value of the cell there (w), which a block drawn
        /// by itself gets from its uniforms (see <see cref="SetSurfaceCell"/>; BatchedVS of Scene.fx).
        /// </summary>
        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BatchVertex : IVertexType
        {
            public Vector3 Position;
            public Vector3 Normal;
            public Vector4 Local;

            public static readonly VertexDeclaration Declaration = new VertexDeclaration(
                new VertexElement(0, VertexElementFormat.Vector3, VertexElementUsage.Position, 0),
                new VertexElement(12, VertexElementFormat.Vector3, VertexElementUsage.Normal, 0),
                new VertexElement(24, VertexElementFormat.Vector4, VertexElementUsage.TextureCoordinate, 0));

            VertexDeclaration IVertexType.VertexDeclaration => Declaration;
        }

        /// <summary>
        /// What the parts batched into one share: the finish of the material, the surface and the look of the classic lighting
        /// (the effect of the first of them draws them all, see <see cref="DrawClassicPart"/>).
        /// </summary>
        private readonly record struct BatchMaterial(Surface Surface, Vector3 Diffuse, Vector3 Emissive, float Specular, float Metallic,
            float Roughness, Vector3 ClassicDiffuse, Vector3 ClassicEmissive, Vector3 ClassicSpecular, float SpecularPower);

        /// <summary>The triangles of a material in a piece, as they are gathered: in parts of at most <see cref="BatchVertices"/>.</summary>
        private sealed class BatchBuilder
        {
            public ModelPart Material;
            public readonly List<(List<BatchVertex> Vertices, List<ushort> Indices)> Parts = new List<(List<BatchVertex>, List<ushort>)>();
        }

        /// <summary>
        /// A model as it stands square in a cell (see <see cref="HiddenFaces"/>): its whole sides, and the side each triangle
        /// of each opaque part lies on (-1 for none), by the part.
        /// </summary>
        private sealed class BlockShape
        {
            public int WholeSides;
            public readonly Dictionary<ModelPart, sbyte[]> Sides = new Dictionary<ModelPart, sbyte[]>();
        }

        /// <summary>The triangles of a part of a model in the coordinates of its mesh (before its bone transform).</summary>
        private sealed class PartGeometry
        {
            public Vector3[] Positions;
            public Vector3[] Normals;
            //Three numbers of the vertices a triangle
            public int[] Triangles;
        }

        /// <summary>
        /// Batches models that never move, the blocks and the scenery of a level, into few draws, as a driver spends time on
        /// each draw (see <see cref="SortOpaqueParts"/>): the triangles of each material are gathered from all the models in
        /// pieces of the level (<see cref="BatchCells"/> cells long, each layer by itself), in the coordinates of the level,
        /// each vertex with the cell of its surface (<see cref="BatchVertex"/>). The faces that lie against a whole side of
        /// a cell of another block are left out (<see cref="HiddenFaces"/>). The parts that change as they are drawn (lamps,
        /// glass, painted parts, textures, the road of a classic block with its <see cref="TestSurface"/>) are added as they
        /// are, with the lamps of their models.
        /// <para>
        /// Valley, a level of the off-road style, drew about 3,100 parts a frame one by one; a Raspberry Pi spent about
        /// 11 µs of the CPU on each (2026-12-14). Not on Android, where the vertices of a model cannot be read back from the
        /// graphics card.
        /// </para>
        /// </summary>
        /// <param name="models">
        /// The models, where they stand in the level (its placement comes with <see cref="Add(ModelBatch, Matrix)"/>; a
        /// surface is laid by the cells of the level), and whether each is a block of the level (see <see cref="TestSurface"/>).
        /// </param>
        public ModelBatch Batch(IEnumerable<(Model Model, Matrix World, bool Block)> models)
        {
            var placed = models.Select(m => (Data: GetModelData(m.Model), m.World, m.Block)).ToList();
            var vertexData = new Dictionary<VertexBuffer, byte[]>();
            var indexData = new Dictionary<IndexBuffer, int[]>();
            var geometry = new Dictionary<ModelPart, PartGeometry>();
            PartGeometry GeometryOf(ModelPart part)
            {
                if (!geometry.TryGetValue(part, out PartGeometry g))
                    geometry.Add(part, g = ReadGeometry(part, vertexData, indexData));
                return g;
            }

            //The cells of the blocks that stand square (around their origins), and their whole sides, which hide the faces of
            //their neighbours: found once for each model turned so (most blocks of a level are a few models)
            var hidden = new HiddenFaces(CellSteps);
            var shapes = new Dictionary<(ModelData, Matrix), BlockShape>();
            var cells = new (int X, int Y, int Z)[placed.Count];
            var blockShapes = new BlockShape[placed.Count];
            for (int block = 0; block < placed.Count; block++)
            {
                (ModelData data, Matrix world, _) = placed[block];
                if (!IsSquare(world))
                    continue;
                Vector3 cell = Round(world.Translation / SurfaceCell * CellSteps);
                cells[block] = ((int)cell.X, (int)cell.Y, (int)cell.Z);
                Matrix turned = world;
                turned.Translation = Vector3.Zero;
                if (!shapes.TryGetValue((data, turned), out BlockShape shape))
                    shapes.Add((data, turned), shape = ShapeOf(data, turned, GeometryOf));
                blockShapes[block] = shape;
                hidden.AddBlock(block, cells[block].X, cells[block].Y, cells[block].Z, shape.WholeSides);
            }

            var builders = new Dictionary<(int X, int Z, BatchMaterial Material), BatchBuilder>();
            var batchItems = new List<DrawItem>();
            int[] map = Array.Empty<int>();
            for (int block = 0; block < placed.Count; block++)
            {
                (ModelData data, Matrix blockWorld, bool isBlock) = placed[block];
                if (UnbatchedOf(data) is ModelData rest)
                    batchItems.Add(new DrawItem(rest, blockWorld, default, isBlock, default));
                int covered = blockShapes[block] == null ? 0 : hidden.CoveredSides(block, cells[block].X, cells[block].Y, cells[block].Z);

                foreach (ModelPart part in data.Parts)
                {
                    if (!IsBatchable(part))
                        continue;
                    PartGeometry g = GeometryOf(part);
                    sbyte[] sides = covered != 0 ? blockShapes[block].Sides[part] : null;
                    Matrix world = part.Transform * blockWorld;
                    //The cell of the surface as SetSurfaceCell takes it: the one the origin of the part is in
                    Vector3 cell = Round(world.Translation / SurfaceCell);
                    Vector3 cellMiddle = cell * SurfaceCell;
                    var seeds = new SurfaceNoise.CellSeeds((int)cell.X, (int)cell.Y, (int)cell.Z);
                    var key = (FloorDivide((int)cell.X, BatchCells), (int)cell.Z, MaterialOf(part));
                    if (!builders.TryGetValue(key, out BatchBuilder builder))
                        builders.Add(key, builder = new BatchBuilder { Material = part });

                    if (map.Length < g.Positions.Length)
                        map = new int[g.Positions.Length * 2];
                    Array.Fill(map, -1, 0, g.Positions.Length);
                    if (builder.Parts.Count == 0)
                        builder.Parts.Add((new List<BatchVertex>(), new List<ushort>()));

                    for (int t = 0; t < g.Triangles.Length; t += 3)
                    {
                        if (sides != null && sides[t / 3] >= 0 && (covered & (1 << sides[t / 3])) != 0)
                            continue;
                        (List<BatchVertex> vertices, List<ushort> indices) = builder.Parts[^1];
                        if (vertices.Count + 3 > BatchVertices)
                        {
                            builder.Parts.Add((vertices = new List<BatchVertex>(), indices = new List<ushort>()));
                            Array.Fill(map, -1, 0, g.Positions.Length);
                        }
                        for (int corner = 0; corner < 3; corner++)
                        {
                            int vertex = g.Triangles[t + corner];
                            if (map[vertex] < 0)
                            {
                                map[vertex] = vertices.Count;
                                Vector3 position = Vector3.Transform(g.Positions[vertex], world);
                                Vector3 local = (position - cellMiddle) / SurfaceCell;
                                vertices.Add(new BatchVertex
                                {
                                    Position = position,
                                    Normal = Vector3.Normalize(Vector3.TransformNormal(g.Normals[vertex], world)),
                                    Local = new Vector4(local, seeds.At(local.X, local.Y, local.Z))
                                });
                            }
                            indices.Add((ushort)map[vertex]);
                        }
                    }
                }
            }

            //A model of each piece, a part of it for each material (and each of its parts of at most BatchVertices)
            foreach (var piece in builders.GroupBy(builder => (builder.Key.X, builder.Key.Z)))
            {
                var parts = new List<ModelPart>();
                var box = new BoundingBox(new Vector3(float.MaxValue), new Vector3(float.MinValue));
                foreach (BatchBuilder builder in piece.Select(entry => entry.Value))
                {
                    foreach ((List<BatchVertex> vertices, List<ushort> indices) in builder.Parts)
                    {
                        if (indices.Count == 0)
                            continue;
                        var vertexBuffer = new VertexBuffer(device, BatchVertex.Declaration, vertices.Count, BufferUsage.WriteOnly);
                        vertexBuffer.SetData(vertices.ToArray());
                        var indexBuffer = new IndexBuffer(device, IndexElementSize.SixteenBits, indices.Count, BufferUsage.WriteOnly);
                        indexBuffer.SetData(indices.ToArray());
                        batchBuffers.Add(vertexBuffer);
                        batchBuffers.Add(indexBuffer);
                        parts.Add(builder.Material.BatchedIn(vertexBuffer, indexBuffer, indices.Count / 3, BufferNumber(vertexBuffer)));
                        foreach (BatchVertex vertex in vertices)
                        {
                            box.Min = Vector3.Min(box.Min, vertex.Position);
                            box.Max = Vector3.Max(box.Max, vertex.Position);
                        }
                    }
                }
                if (parts.Count > 0)
                {
                    var model = new ModelData { Parts = parts.ToArray(), Bounds = BoundingSphere.CreateFromBoundingBox(box), Lamps = Array.Empty<LampData>() };
                    batchItems.Add(new DrawItem(model, Matrix.Identity, default, false, default));
                }
            }

            var batch = new ModelBatch();
            batches.Add(batch, batchItems);
            return batch;
        }

        /// <summary>Adds the models of a batch to the scene, the level they belong to placed in the world so.</summary>
        public void Add(ModelBatch batch, Matrix placement)
        {
            foreach (DrawItem item in batches[batch])
                items.Add(new DrawItem(item.Model, item.World * placement, item.Paint, item.Block, item.Mud));
        }

        /// <summary>
        /// A part can be batched: it is drawn the same in every frame and wherever it is, by its material and its surface
        /// alone (not a lamp, which shines when it is on, not glass, drawn after the rest from the back to the front, not a
        /// painted part, not the road of a classic block, which <see cref="TestSurface"/> may change, and nothing with a
        /// texture or coloured vertices, which the vertices of a batch do not carry).
        /// </summary>
        private bool IsBatchable(ModelPart part)
        {
            return !part.IsTransparent && part.Lamp == Lamp.None && part.Paint == PaintPart.None && !part.ClassicRoad
                && part.Texture == null && !part.Effect.VertexColorEnabled && HasPlainVertices(part);
        }

        /// <summary>The vertices of the part have their position and normal in three floats, which <see cref="ReadGeometry"/> reads.</summary>
        private bool HasPlainVertices(ModelPart part)
        {
            VertexDeclaration declaration = part.VertexBuffer.VertexDeclaration;
            if (!plainVertices.TryGetValue(declaration, out bool plain))
            {
                VertexElement[] elements = declaration.GetVertexElements();
                plain = elements.Count(e => e.VertexElementUsage == VertexElementUsage.Position && e.UsageIndex == 0 && e.VertexElementFormat == VertexElementFormat.Vector3) == 1
                    && elements.Count(e => e.VertexElementUsage == VertexElementUsage.Normal && e.UsageIndex == 0 && e.VertexElementFormat == VertexElementFormat.Vector3) == 1;
                plainVertices.Add(declaration, plain);
            }
            return plain;
        }

        /// <summary>The parts of a model that are not batched, with its lamps; null where it has neither.</summary>
        private ModelData UnbatchedOf(ModelData data)
        {
            if (unbatched.TryGetValue(data, out ModelData rest))
                return rest;
            ModelPart[] parts = data.Parts.Where(part => !IsBatchable(part)).ToArray();
            rest = parts.Length == 0 && data.Lamps.Length == 0 ? null
                : parts.Length == data.Parts.Length ? data
                : new ModelData { Parts = parts, Bounds = data.Bounds, Lamps = data.Lamps };
            unbatched.Add(data, rest);
            return rest;
        }

        private static BatchMaterial MaterialOf(ModelPart part)
        {
            BasicEffect classic = part.Effect;
            return new BatchMaterial(part.Surface, part.Diffuse, part.Emissive, part.Specular, part.Metallic, part.Roughness,
                classic.DiffuseColor, classic.EmissiveColor, classic.SpecularColor, classic.SpecularPower);
        }

        /// <summary>The shape of a model turned square so in the cell around its origin (see <see cref="BlockShape"/>).</summary>
        private BlockShape ShapeOf(ModelData data, Matrix turned, Func<ModelPart, PartGeometry> geometryOf)
        {
            var shape = new BlockShape();
            var corners = new List<NumericsVector3>();
            var normals = new List<NumericsVector3>();
            foreach (ModelPart part in data.Parts)
            {
                //Glass hides nothing; the parts that are not batched need no sides, the others can be read
                if (part.IsTransparent || !HasPlainVertices(part))
                    continue;
                PartGeometry g = geometryOf(part);
                Matrix world = part.Transform * turned;
                var sides = new sbyte[g.Triangles.Length / 3];
                for (int t = 0; t < g.Triangles.Length; t += 3)
                {
                    NumericsVector3 a = Numerics(Vector3.Transform(g.Positions[g.Triangles[t]], world));
                    NumericsVector3 b = Numerics(Vector3.Transform(g.Positions[g.Triangles[t + 1]], world));
                    NumericsVector3 c = Numerics(Vector3.Transform(g.Positions[g.Triangles[t + 2]], world));
                    NumericsVector3 normal = Numerics(Vector3.TransformNormal(g.Normals[g.Triangles[t]] + g.Normals[g.Triangles[t + 1]] + g.Normals[g.Triangles[t + 2]], world));
                    sides[t / 3] = (sbyte)HiddenFaces.SideOf(a, b, c, normal, SurfaceCell);
                    corners.Add(a);
                    corners.Add(b);
                    corners.Add(c);
                    normals.Add(normal);
                    normals.Add(normal);
                    normals.Add(normal);
                }
                shape.Sides.Add(part, sides);
            }
            shape.WholeSides = HiddenFaces.WholeSides(corners, normals, SurfaceCell);
            return shape;
        }

        /// <summary>The axes of the matrix lie along the axes of the world: the faces of a box stay the faces of a box.</summary>
        private static bool IsSquare(Matrix world)
        {
            foreach (Vector3 axis in new[] { world.Right, world.Up, world.Backward })
            {
                float length = axis.Length();
                int along = (MathF.Abs(axis.X) > SquareTolerance * length ? 1 : 0) + (MathF.Abs(axis.Y) > SquareTolerance * length ? 1 : 0)
                    + (MathF.Abs(axis.Z) > SquareTolerance * length ? 1 : 0);
                if (along != 1)
                    return false;
            }
            return true;
        }

        /// <summary>
        /// The triangles of a part read back from the buffers of its model (the buffers of a model read once and kept in
        /// the dictionaries for its other parts): the positions and normals of the vertices they use, renumbered from 0.
        /// </summary>
        private static PartGeometry ReadGeometry(ModelPart part, Dictionary<VertexBuffer, byte[]> vertexData, Dictionary<IndexBuffer, int[]> indexData)
        {
            VertexDeclaration declaration = part.VertexBuffer.VertexDeclaration;
            VertexElement[] elements = declaration.GetVertexElements();
            int positionOffset = elements.First(e => e.VertexElementUsage == VertexElementUsage.Position && e.UsageIndex == 0).Offset;
            int normalOffset = elements.First(e => e.VertexElementUsage == VertexElementUsage.Normal && e.UsageIndex == 0).Offset;
            int stride = declaration.VertexStride;
            if (!vertexData.TryGetValue(part.VertexBuffer, out byte[] vertices))
            {
                vertices = new byte[part.VertexBuffer.VertexCount * stride];
                part.VertexBuffer.GetData(vertices);
                vertexData.Add(part.VertexBuffer, vertices);
            }
            if (!indexData.TryGetValue(part.IndexBuffer, out int[] indices))
            {
                if (part.IndexBuffer.IndexElementSize == IndexElementSize.SixteenBits)
                {
                    var shorts = new ushort[part.IndexBuffer.IndexCount];
                    part.IndexBuffer.GetData(shorts);
                    indices = shorts.Select(index => (int)index).ToArray();
                }
                else
                {
                    indices = new int[part.IndexBuffer.IndexCount];
                    part.IndexBuffer.GetData(indices);
                }
                indexData.Add(part.IndexBuffer, indices);
            }

            var numbers = new Dictionary<int, int>();
            var positions = new List<Vector3>();
            var normals = new List<Vector3>();
            int[] triangles = new int[part.PrimitiveCount * 3];
            for (int i = 0; i < triangles.Length; i++)
            {
                int vertex = part.VertexOffset + indices[part.StartIndex + i];
                if (!numbers.TryGetValue(vertex, out int number))
                {
                    numbers.Add(vertex, number = positions.Count);
                    positions.Add(MemoryMarshal.Read<Vector3>(vertices.AsSpan(vertex * stride + positionOffset)));
                    normals.Add(MemoryMarshal.Read<Vector3>(vertices.AsSpan(vertex * stride + normalOffset)));
                }
                triangles[i] = number;
            }
            return new PartGeometry { Positions = positions.ToArray(), Normals = normals.ToArray(), Triangles = triangles };
        }

        private static int FloorDivide(int value, int divisor)
        {
            return (int)MathF.Floor(value / (float)divisor);
        }

        private static Vector3 Round(Vector3 vector) => new Vector3(MathF.Round(vector.X), MathF.Round(vector.Y), MathF.Round(vector.Z));

        private static NumericsVector3 Numerics(Vector3 vector) => new NumericsVector3(vector.X, vector.Y, vector.Z);
    }
}
