using CS2M.BaseGame;
using CS2M.BaseGame.Commands;
using NUnit.Framework;

namespace CS2M.Test
{
    public class NewContentTest
    {
        [Test]
        public void FindsWhatACommandWouldBuild()
        {
            Assert.That(NewContent.PrefabNames(new PlaceCommand
            {
                Definitions = new[] { new DefinitionData { Prefab = "a", OwnerPrefab = "b" }, null, new DefinitionData { SubPrefab = "a" } }
            }), Is.EquivalentTo(new[] { "a", "b" }));
            Assert.That(NewContent.PrefabNames(new NetDiffCommand { CreatedEdges = new[] { new EdgeData { Prefab = "road" } } }),
                Is.EquivalentTo(new[] { "road" }));
            Assert.That(NewContent.PrefabNames(new ZoneCellsCommand { ZoneNames = new[] { "", "zone" } }),
                Is.EquivalentTo(new[] { "zone" }));
            Assert.That(NewContent.PrefabNames(new AreaChangeCommand
            {
                Created = new[] { new AreaData { Prefab = "new" } },
                Updated = new[] { new AreaUpdate { New = new AreaData { Prefab = "changed" } }, new AreaUpdate() },
                Deleted = new[] { new AreaKey { Prefab = "gone" } }
            }), Is.EquivalentTo(new[] { "new", "changed" }));
        }

        [Test]
        public void EmptyCommandsAddNothing()
        {
            Assert.That(NewContent.PrefabNames(new PlaceCommand()), Is.Empty);
            Assert.That(NewContent.PrefabNames(new RoadCommand()), Is.Empty);
            Assert.That(NewContent.PrefabNames(new RoadUpgradeCommand()), Is.Empty);
            Assert.That(NewContent.PrefabNames(new AreaChangeCommand()), Is.Empty);
            Assert.That(NewContent.PrefabNames(new TransitLineCommand()), Is.Empty);
            Assert.That(NewContent.PrefabNames(new ZoneCellsCommand()), Is.Empty);
            Assert.That(NewContent.PrefabNames(new BulldozeCommand()), Is.Empty);
        }
    }
}
