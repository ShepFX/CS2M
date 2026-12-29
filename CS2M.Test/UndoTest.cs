using System;
using System.Collections.Generic;
using CS2M.BaseGame;
using CS2M.BaseGame.Commands;
using NUnit.Framework;

namespace CS2M.Test
{
    public class UndoTest
    {
        private static EdgeData Edge(float from, float to, string prefab = "Road") =>
            new EdgeData { Prefab = prefab, Curve = new[] { from, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, to, 0f, 0f } };

        private static UndoAction Action(int stroke, float time = 0f, UndoKind kind = UndoKind.Road) =>
            new UndoAction { Kind = kind, Stroke = stroke, Time = time };

        private static UndoAction Create(int stroke, params EdgeData[] edges)
        {
            UndoAction action = Action(stroke);
            foreach (EdgeData edge in edges)
            {
                action.CreatedEdges[UndoKeys.Edge(edge)] = edge;
            }

            return action;
        }

        private static AreaData Area(float size) => new AreaData { Prefab = "District", Nodes = new[] { 0f, 0f, 0f, 0f, size, 0f, 0f, 0f, 0f, 0f, size, 0f } };

        private static UndoAction Zone(int stroke, string before, string after)
        {
            UndoAction action = Action(stroke, kind: UndoKind.Zoning);
            var block = new UndoZoneBlock { Block = new ZoneCellsCommand { SizeX = 6, SizeY = 6 } };
            block.Cells[3] = new UndoChange<string> { Before = before, After = after };
            action.Zones[UndoKeys.Block(block.Block)] = block;
            return action;
        }

        [Test]
        public void EachPressIsItsOwnAction()
        {
            var history = new UndoHistory();
            history.Add(Create(1, Edge(0, 10)));
            history.Add(Create(2, Edge(10, 20)));
            Assert.That(history.Count, Is.EqualTo(2));
            history.DropLast();
            Assert.That(history.Last.CreatedEdges.ContainsKey(UndoKeys.Edge(Edge(0, 10))), Is.True);
        }

        [Test]
        public void OneDragIsOneAction()
        {
            var history = new UndoHistory();
            history.Add(Create(1, Edge(0, 10)));
            history.Add(Create(1, Edge(10, 20)));
            Assert.That(history.Count, Is.EqualTo(1));
            Assert.That(history.Last.CreatedEdges, Has.Count.EqualTo(2));
        }

        [Test]
        public void ALongPauseOrAnotherToolStartsANewAction()
        {
            var history = new UndoHistory();
            history.Add(Create(1, Edge(0, 10)));
            UndoAction late = Create(1, Edge(10, 20));
            late.Time = 5f;
            history.Add(late);
            UndoAction other = Zone(1, "", "Low");
            other.Time = 5f;
            history.Add(other);
            Assert.That(history.Count, Is.EqualTo(3));
        }

        [Test]
        public void WhatADragMadeAndRemovedAgainIsForgotten()
        {
            UndoAction action = Create(1, Edge(0, 100));
            UndoAction split = Create(1, Edge(0, 50), Edge(50, 100));
            split.RemovedEdges[UndoKeys.Edge(Edge(0, 100))] = Edge(0, 100);
            action.Merge(split);
            Assert.That(action.RemovedEdges, Is.Empty);
            Assert.That(action.CreatedEdges, Has.Count.EqualTo(2));
        }

        [Test]
        public void ZoningGoesBackToWhatItWasBeforeTheDrag()
        {
            UndoAction action = Zone(1, "", "Low");
            action.Merge(Zone(1, "Low", "High"));
            UndoZoneBlock block = action.Zones[UndoKeys.Block(new ZoneCellsCommand { SizeX = 6, SizeY = 6 })];
            Assert.That(block.Cells[3].Before, Is.EqualTo(""));
            Assert.That(block.Cells[3].After, Is.EqualTo("High"));
        }

        [Test]
        public void AreasReshapedTwiceKeepTheFirstOutline()
        {
            UndoAction action = Action(1);
            action.ReshapedAreas[UndoKeys.Area(Area(20))] = new UndoChange<AreaData> { Before = Area(10), After = Area(20) };
            UndoAction next = Action(1);
            next.ReshapedAreas[UndoKeys.Area(Area(30))] = new UndoChange<AreaData> { Before = Area(20), After = Area(30) };
            action.Merge(next);
            Assert.That(action.ReshapedAreas, Has.Count.EqualTo(1));
            Assert.That(action.ReshapedAreas[UndoKeys.Area(Area(30))].Before.Nodes[4], Is.EqualTo(10f));

            UndoAction removed = Action(1);
            removed.RemovedAreas[UndoKeys.Area(Area(30))] = Area(30);
            action.Merge(removed);
            Assert.That(action.ReshapedAreas, Is.Empty);
            Assert.That(action.RemovedAreas.ContainsKey(UndoKeys.Area(Area(10))), Is.True);
        }

        [Test]
        public void NothingIsRememberedForAnEmptyAction()
        {
            var history = new UndoHistory();
            history.Add(Action(1));
            Assert.That(history.Last, Is.Null);
            history.Add(Create(1, Edge(0, 10)));
            UndoAction cost = Action(1);
            cost.Cost = 50;
            history.Add(cost);
            Assert.That(history.Last.Cost, Is.EqualTo(50));
        }

        [Test]
        public void WhatCannotBeUndoneIsRememberedOnceAndHidesWhatIsBefore()
        {
            var history = new UndoHistory();
            history.Add(Create(1, Edge(0, 10)));
            for (int stroke = 2; stroke < 50; stroke++)
            {
                UndoAction terrain = Action(stroke, kind: UndoKind.Terrain);
                terrain.Impossible = true;
                history.Add(terrain);
            }

            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history.Last.Impossible, Is.True);
            history.DropLast();
            Assert.That(history.Last.Impossible, Is.False);
        }

        [Test]
        public void OnlyTheLastActionsAreKept()
        {
            var history = new UndoHistory();
            for (int i = 0; i < UndoHistory.MaxActions + 5; i++)
            {
                history.Add(Create(i, Edge(i, i + 1)));
            }

            Assert.That(history.Count, Is.EqualTo(UndoHistory.MaxActions));
        }

        [Test]
        public void TooMuchAtOnceCannotBeUndone()
        {
            var history = new UndoHistory();
            for (int i = 0; i <= UndoHistory.MaxSize; i++)
            {
                history.Add(Create(1, Edge(i, i + 1)));
            }

            Assert.That(history.Count, Is.EqualTo(1));
            Assert.That(history.Last.Impossible, Is.True);
        }

        private static UndoLot Lot(float x, float z, float degrees = 0f) => new UndoLot
        {
            X = x, Z = z, HalfWidth = 8f, HalfDepth = 16f,
            DirX = (float)Math.Cos(degrees * Math.PI / 180), DirZ = (float)Math.Sin(degrees * Math.PI / 180)
        };

        [Test]
        public void LotsSideBySideDoNotOverlap()
        {
            Assert.That(Lot(0, 0).Shrunk(0.5f).Overlaps(Lot(16, 0).Shrunk(0.5f)), Is.False);
            Assert.That(Lot(0, 0).Overlaps(Lot(12, 0)), Is.True);
            // back to back, one turned around
            Assert.That(Lot(0, 0).Shrunk(0.5f).Overlaps(Lot(0, 32, 180f).Shrunk(0.5f)), Is.False);
        }

        [Test]
        public void TurnedLots()
        {
            // a quarter turn: 16 deep, now sideways
            Assert.That(Lot(0, 0).Overlaps(Lot(22, 0, 90f)), Is.True);
            Assert.That(Lot(0, 0).Overlaps(Lot(25, 0, 90f)), Is.False);
            // their bounding boxes overlap, the lots don't
            Assert.That(Lot(0, 0).Overlaps(Lot(21, 22, 45f)), Is.False);
            Assert.That(Lot(0, 0, 90f).Contains(15, 0), Is.True);
            Assert.That(Lot(0, 0, 90f).Contains(0, 15), Is.False);
        }

        [Test]
        public void OutlinesThatShareABorderDoNotOverlap()
        {
            float[] a = { 0, 0, 100, 0, 100, 100, 0, 100 };
            Assert.That(UndoOutline.Overlap(a, new float[] { 100, 0, 200, 0, 200, 100, 100, 100 }), Is.False);
            Assert.That(UndoOutline.Overlap(a, new float[] { 90, 0, 200, 0, 200, 100, 90, 100 }), Is.True);
            Assert.That(UndoOutline.Overlap(a, new float[] { 300, 0, 400, 0, 400, 100 }), Is.False);
        }

        [Test]
        public void OutlinesInsideOrEqualOverlap()
        {
            float[] a = { 0, 0, 100, 0, 100, 100, 0, 100 };
            Assert.That(UndoOutline.Overlap(a, a), Is.True);
            Assert.That(UndoOutline.Overlap(a, new float[] { 40, 40, 40, 60, 60, 60, 60, 40 }), Is.True);
            // a cross: no corner of either lies in the other
            Assert.That(UndoOutline.Overlap(a, new float[] { -50, 40, 150, 40, 150, 60, -50, 60 }), Is.True);
        }

        [Test]
        public void TreesKeepTheirAge()
        {
            foreach (KeyValuePair<int, float[]> state in new Dictionary<int, float[]>
                     {
                         [0] = new[] { 0f, 0.1f }, [1] = new[] { 0.1f, 0.25f }, [2] = new[] { 0.25f, 0.6f },
                         [4] = new[] { 0.6f, 0.95f }, [8] = new[] { 0.95f, 1f }
                     })
            {
                Assert.That(UndoTree.Age(state.Key, 0), Is.GreaterThan(state.Value[0]));
                Assert.That(UndoTree.Age(state.Key, 255), Is.LessThan(state.Value[1]));
            }

            // the game's own formula for an adult gives the same growth back
            Assert.That((int)((UndoTree.Age(2, 100) - 0.25f) * 731.4286f), Is.EqualTo(100));
        }
    }
}
