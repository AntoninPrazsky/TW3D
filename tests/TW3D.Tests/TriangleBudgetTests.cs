using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TW3D.Shared;
using Xunit;

namespace TW3D.Tests
{
    /// <summary>
    /// The budgets of triangles of the models (#78), for 45 to 60 fps on a Raspberry Pi 5 at 720p: the models of the blocks
    /// and the decoration are low-poly, coloured by their materials, their fine detail drawn by the surface shader, and
    /// what does not show from the camera is not modelled. Measured on the Pi on 2026-12-17: the frame rate of an
    /// off-road level follows the triangles of its models (valley at 2.5 million 35 fps, at 0.62 million 42 fps, without
    /// its backdrop 48 fps).
    /// </summary>
    public class TriangleBudgetTests
    {
        /// <summary>A cell of the off-road ground under the road (the look of a block of the group Ground): it fills most cells of an off-road level.</summary>
        public const int GroundCell = 300;

        /// <summary>A piece of the backdrop (the group Backdrop), in the deeper back layers.</summary>
        public const int Backdrop = 1000;

        /// <summary>All the blocks of the layers of a level in their looks, its dynamic objects and its scenery.</summary>
        public const int Level = 400_000;

        /// <summary>
        /// Over their budget, to be made simpler (#78): each at most this many triangles, and out of the list once it is
        /// within its budget.
        /// </summary>
        private static readonly Dictionary<string, int> OverBudget = new Dictionary<string, int>
        {
            ["Levels/mod/bk1"] = 4996,
            ["Levels/mod/bk2"] = 2946,
            ["Levels/mod/bk3"] = 1988,
            ["Levels/mod/bk4"] = 3734,
            ["valley"] = 694904,
            ["ridge"] = 573686,
            ["creek"] = 526738,
            ["swamp"] = 510938,
        };

        private readonly Catalog catalog = Repository.LoadCatalog();
        private readonly Dictionary<string, int> triangles = new Dictionary<string, int>();

        public static IEnumerable<object[]> ShippedLevels => Repository.LevelNames().Select(name => new object[] { name });

        [Fact]
        public void EveryCellOfTheOffroadGroundIsWithinItsBudget()
        {
            List<string> models = Group("Ground").Select(block => block.LookAsset("offroad")).ToList();
            Assert.NotEmpty(models);
            Assert.All(models, model => Assert.True(Triangles(model) <= GroundCell, model + ": " + Triangles(model)));
        }

        [Fact]
        public void EveryPieceOfTheBackdropIsWithinItsBudget()
        {
            List<string> models = Group("Backdrop").Select(block => block.ModelAsset).ToList();
            Assert.NotEmpty(models);
            Assert.All(models, model => AssertWithin(model, Triangles(model), Backdrop));
        }

        [Theory]
        [MemberData(nameof(ShippedLevels))]
        public void EveryLevelIsWithinItsBudget(string level)
        {
            AssertWithin(level, LevelModels(LevelFile.Load(Repository.LevelPath(level))).Sum(Triangles), Level);
        }

        [Fact]
        public void TheTrianglesOfAModelAreThoseOfItsFacesFannedOut()
        {
            //a1go: the flat top of the ground in grass, the earth under it a box
            Assert.Equal(12, Triangles("Levels/mod/a1go"));
            Assert.Contains("Levels/mod/a1o", LevelModels(new LevelData { Style = "offroad", Middle = { new BlockPlacement { Block = "a1" } } }));
        }

        /// <summary>Within the budget, or for one over it within its count in <see cref="OverBudget"/>.</summary>
        private static void AssertWithin(string name, int count, int budget)
        {
            if (OverBudget.TryGetValue(name, out int over))
            {
                Assert.True(count > budget, name + " is within its budget (" + count + "): take it out of the list of those over it");
                Assert.True(count <= over, name + ": " + count + ", more than the " + over + " it had");
            }
            else
                Assert.True(count <= budget, name + ": " + count + " triangles, over the budget of " + budget);
        }

        private IEnumerable<BlockType> Group(string group) => catalog.Blocks.Where(block => block.Group == group);

        /// <summary>The models a level draws (each as many times as it does): the blocks in their looks, as the game picks them, the objects and the scenery.</summary>
        private IEnumerable<string> LevelModels(LevelData level)
        {
            string[] looks = RoadLooks.Of(level.Middle.Select(RoadBlock.Of).ToList(), level.Style, catalog);
            for (int i = 0; i < level.Middle.Count; i++)
                yield return catalog.FindBlock(level.Middle[i].Block).LookAsset(looks[i]);
            foreach (BlockPlacement placement in level.Back.Concat(level.Front))
                yield return catalog.FindBlock(placement.Block).LookAsset(level.StyleOf(placement));
            foreach (ObjectPlacement placement in level.Objects)
                yield return ObjectType.ModelAsset(placement.Model);
            foreach (SceneryPlacement placement in level.Scenery)
                yield return catalog.FindScenery(placement.Model).ModelAsset;
        }

        /// <summary>The triangles of a model (an asset name of content/): each face of its OBJ file a fan of them.</summary>
        private int Triangles(string model)
        {
            if (!triangles.TryGetValue(model, out int count))
            {
                count = File.ReadLines(Path.Combine(Repository.Content, model + ".obj"))
                    .Where(line => line.StartsWith("f ", StringComparison.Ordinal))
                    .Sum(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length - 3);
                triangles[model] = count;
            }
            return count;
        }
    }
}
