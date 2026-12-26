using System;
using System.Collections.Generic;
using System.Linq;
using CS2M.API.Commands;
using CS2M.BaseGame;
using CS2M.BaseGame.Commands;
using CS2M.Networking;
using NUnit.Framework;

namespace CS2M.Test
{
    public class PermissionsTest
    {
        private double _time;

        private PlayerPermissions New() => new PlayerPermissions(() => _time);

        [Test]
        public void EverythingIsAllowedAtFirst()
        {
            PlayerPermissions players = New();
            foreach (Permission permission in Permissions.Each)
            {
                Assert.That(players.Accepts("Ann", permission), Is.True);
            }
        }

        [Test]
        public void TurningOffIsForThatPlayerAndThatPermission()
        {
            PlayerPermissions players = New();
            players.Set("Ann", Permission.All & ~Permission.Money);
            _time += 10;
            Assert.That(players.Accepts("Ann", Permission.Money), Is.False);
            Assert.That(players.Accepts("Ann", Permission.Build), Is.True);
            Assert.That(players.Accepts("Ann", Permission.None), Is.True);
            Assert.That(players.Accepts("Bob", Permission.Money), Is.True);
        }

        [Test]
        public void WhatWasAlreadyOnItsWayIsStillAccepted()
        {
            PlayerPermissions players = New();
            players.Set("Ann", Permission.None);
            _time += 1;
            Assert.That(players.Accepts("Ann", Permission.Build), Is.True);
            _time += 3;
            Assert.That(players.Accepts("Ann", Permission.Build), Is.False);
        }

        [Test]
        public void TurningOnWorksAtOnce()
        {
            PlayerPermissions players = New();
            players.Set("Ann", Permission.None);
            _time += 10;
            players.Set("Ann", Permission.Speed);
            Assert.That(players.Accepts("Ann", Permission.Speed), Is.True);
            Assert.That(players.Accepts("Ann", Permission.Build), Is.False);
        }

        [Test]
        public void JoiningAgainKeepsThem()
        {
            PlayerPermissions players = New();
            players.Set("Ann", Permission.Build);
            players.Default = Permission.None;
            _time += 10;
            Assert.That(players.Get("ann"), Is.EqualTo(Permission.Build));
            Assert.That(players.Get("Bob"), Is.EqualTo(Permission.None));
            Assert.That(players.Accepts("Bob", Permission.Build), Is.False);
        }

        [Test]
        public void ANewDefaultLeavesWhoIsInTheSessionAlone()
        {
            PlayerPermissions players = New();
            players.Get("Ann");
            players.Default = Permission.None;
            Assert.That(players.Get("Ann"), Is.EqualTo(Permission.All));
        }

        [Test]
        public void EveryCommandThatChangesTheCityNeedsAPermission()
        {
            // these don't change it, or are only sent by the host (CommandPolicy refuses them from a joiner)
            var free = new HashSet<Type> { typeof(CursorCommand), typeof(DesyncReportCommand) };
            IEnumerable<Type> commands = typeof(RoadCommand).Assembly.GetTypes()
                .Where(type => typeof(CommandBase).IsAssignableFrom(type) && !type.IsAbstract && CommandPolicy.IsJoinerCommand(type));
            foreach (Type type in commands)
            {
                var command = (CommandBase)Activator.CreateInstance(type);
                Assert.That(Permissions.Needed(command) == Permission.None, Is.EqualTo(free.Contains(type)), type.Name);
            }
        }

        [Test]
        public void RemovingAnAreaIsBulldozingButChangingOneIsNot()
        {
            Permission remove = Permissions.Needed(new AreaChangeCommand { Deleted = new[] { new AreaKey() }, Created = new AreaData[0] });
            Permission change = Permissions.Needed(new AreaChangeCommand { Updated = new[] { new AreaUpdate() } });
            Assert.That(Permissions.Allows(Permission.Bulldoze, remove), Is.True);
            Assert.That(Permissions.Allows(Permission.Bulldoze, change), Is.False);
            Assert.That(Permissions.Allows(Permission.Build, change), Is.True);
        }
    }
}
