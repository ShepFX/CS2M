using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CS2M.Networking;
using NUnit.Framework;

namespace CS2M.Test
{
    public class SecureLinkTest
    {
        private const byte Stream = 1;

        private static void Connect(out SecureLink host, out SecureLink joiner)
        {
            host = SecureLink.ForHost(SecureLink.NewSalt());
            joiner = SecureLink.ForJoiner(out byte[] hello);
            Assert.That(host.Handshake(hello, out byte[] answer), Is.True);
            Assert.That(joiner.Handshake(answer, out byte[] last), Is.True);
            Assert.That(host.Handshake(last, out byte[] nothing), Is.True);
            Assert.That(nothing, Is.Null);
            Assert.That(host.Ready && joiner.Ready, Is.True);
        }

        private static byte[] Text(string text) => Encoding.UTF8.GetBytes(text);

        private static byte[] Open(SecureLink link, byte[] data, MessageOrder order = MessageOrder.Each, byte stream = Stream) =>
            link.Open(data, 0, data.Length, stream, order);

        [Test]
        public void BothSidesAgreeAndEveryConnectionIsDifferent()
        {
            Connect(out SecureLink host, out SecureLink joiner);
            Connect(out SecureLink other, out _);
            Assert.That(host.Binding, Is.EqualTo(joiner.Binding));
            Assert.That(host.Code, Is.EqualTo(joiner.Code).And.Match("^[A-Z2-9]{3}-[A-Z2-9]{3}$"));
            Assert.That(host.Salt, Is.EqualTo(joiner.Salt));
            Assert.That(host.Binding, Is.Not.EqualTo(other.Binding));
        }

        [Test]
        public void MessagesArriveInBothDirections()
        {
            Connect(out SecureLink host, out SecureLink joiner);
            foreach (string text in new[] { "", "a", new string('x', 5000) })
            {
                byte[] toHost = joiner.Seal(Text(text), Stream);
                Assert.That(toHost, Has.Length.EqualTo(text.Length + SecureLink.Overhead));
                Assert.That(Open(host, toHost), Is.EqualTo(Text(text)));
                Assert.That(Open(joiner, host.Seal(Text(text), Stream)), Is.EqualTo(Text(text)));
            }
        }

        [Test]
        public void NothingReadableIsSent()
        {
            Connect(out _, out SecureLink joiner);
            byte[] first = joiner.Seal(Text("the same secret"), Stream);
            byte[] second = joiner.Seal(Text("the same secret"), Stream);
            Assert.That(Encoding.ASCII.GetString(first), Does.Not.Contain("secret"));
            Assert.That(first.Skip(4), Is.Not.EqualTo(second.Skip(4)));
        }

        [Test]
        public void AChangedMessageIsRefusedWhereverItWasChanged()
        {
            Connect(out SecureLink host, out SecureLink joiner);
            byte[] good = joiner.Seal(Text("hello"), Stream);
            for (int i = 0; i < good.Length; i++)
            {
                byte[] bad = (byte[])good.Clone();
                bad[i] ^= 1;
                Assert.That(Open(host, bad), Is.Null, $"byte {i}");
            }

            Assert.That(Open(host, good.Take(good.Length - 1).ToArray()), Is.Null);
            Assert.That(Open(host, new byte[3]), Is.Null);
            Assert.That(Open(host, good), Is.Not.Null, "the bad ones don't count");
        }

        [Test]
        public void AMessageCantBeRepeatedSentBackOrMovedToAnotherStream()
        {
            Connect(out SecureLink host, out SecureLink joiner);
            byte[] message = joiner.Seal(Text("hello"), Stream);
            Assert.That(Open(joiner, message), Is.Null, "sent back");
            Assert.That(Open(host, message, MessageOrder.Each, 2), Is.Null, "another stream");
            Assert.That(Open(host, message), Is.Not.Null);
            Assert.That(Open(host, message), Is.Null, "repeated");
        }

        [Test]
        public void InOrderNoneMayBeMissing()
        {
            Connect(out SecureLink host, out SecureLink joiner);
            List<byte[]> sent = Enumerable.Range(0, 3).Select(_ => joiner.Seal(Text("x"), Stream)).ToList();
            Assert.That(Open(host, sent[0]), Is.Not.Null);
            Assert.That(Open(host, sent[2]), Is.Null);
            host.Skip(sent[1], 0, sent[1].Length, Stream, MessageOrder.Each);
            Assert.That(Open(host, sent[2]), Is.Not.Null, "one that was dropped on purpose is counted");
        }

        [Test]
        public void NewestOnlyGoesForward()
        {
            Connect(out SecureLink host, out SecureLink joiner);
            List<byte[]> sent = Enumerable.Range(0, 3).Select(_ => joiner.Seal(Text("x"), Stream)).ToList();
            Assert.That(Open(host, sent[1], MessageOrder.Newest), Is.Not.Null);
            Assert.That(Open(host, sent[0], MessageOrder.Newest), Is.Null);
            Assert.That(Open(host, sent[2], MessageOrder.Newest), Is.Not.Null);
        }

        [Test]
        public void InAnyOrderEachArrivesOnce()
        {
            Connect(out SecureLink host, out SecureLink joiner);
            var random = new Random(1);
            // shuffled within blocks of 64, as LiteNetLib does, past the size of the window
            List<byte[]> sent = Enumerable.Range(0, 3000).Select(_ => joiner.Seal(Text("x"), Stream)).ToList();
            for (int block = 0; block < sent.Count; block += 64)
            {
                foreach (byte[] message in sent.Skip(block).Take(64).OrderBy(_ => random.Next()))
                {
                    Assert.That(Open(host, message, MessageOrder.Any), Is.Not.Null);
                    Assert.That(Open(host, message, MessageOrder.Any), Is.Null);
                }
            }

            Assert.That(sent.Count(message => Open(host, message, MessageOrder.Any) != null), Is.Zero);
        }

        [Test]
        public void AJumpAheadDoesntForgetWhatArrived()
        {
            Connect(out SecureLink host, out SecureLink joiner);
            List<byte[]> sent = Enumerable.Range(0, 2100).Select(_ => joiner.Seal(Text("x"), Stream)).ToList();
            foreach (int i in new[] { 5, 1000, 2060 })
            {
                Assert.That(Open(host, sent[i], MessageOrder.Any), Is.Not.Null, $"{i}");
            }

            foreach (int i in new[] { 5, 1000, 2060, 6 })
            {
                Assert.That(Open(host, sent[i], MessageOrder.Any), Is.Null, $"{i}");
            }

            Assert.That(Open(host, sent[1500], MessageOrder.Any), Is.Not.Null);
        }

        [Test]
        public void AKeyThatDoesntMatchItsHashIsRefused()
        {
            SecureLink host = SecureLink.ForHost(SecureLink.NewSalt());
            SecureLink.ForJoiner(out byte[] hello);
            SecureLink other = SecureLink.ForJoiner(out _);
            host.Handshake(hello, out byte[] answer);
            other.Handshake(answer, out byte[] wrongKey);
            Assert.That(host.Handshake(wrongKey, out _), Is.False);
            Assert.That(host.Ready, Is.False);
        }

        [Test]
        public void AKeyThatGivesAKnownSecretIsRefused()
        {
            SecureLink joiner = SecureLink.ForJoiner(out _);
            byte[] zero = new byte[] { 0xC1, (byte)'S', 1, 2 }.Concat(new byte[32 + SecureLink.SaltSize]).ToArray();
            Assert.That(joiner.Handshake(zero, out _), Is.False);
            Assert.That(joiner.Ready, Is.False);
        }

        [Test]
        public void OtherMessagesAreNoHandshake()
        {
            SecureLink host = SecureLink.ForHost(SecureLink.NewSalt());
            foreach (byte[] data in new[] { new byte[0], new byte[] { 1 }, new byte[] { 0xC1, (byte)'S', 1, 3 }, new byte[40] })
            {
                Assert.That(host.Handshake(data, out _), Is.False);
            }

            Assert.Throws<InvalidOperationException>(() => host.Seal(Text("too early"), Stream));
            Assert.That(Open(host, new byte[100]), Is.Null);
        }

        [Test]
        public void SomeoneInBetweenGivesTheTwoSidesDifferentCodes()
        {
            Connect(out SecureLink host, out SecureLink attackerAsJoiner);
            Connect(out SecureLink attackerAsHost, out SecureLink joiner);
            Assert.That(host.Code, Is.Not.EqualTo(joiner.Code));

            // and what the joiner proves to the attacker is worthless to the host
            byte[] key = PasswordProof.MakeKey("secret", host.Salt);
            byte[] proof = PasswordProof.FromJoiner(key, joiner.Binding);
            Assert.That(PasswordProof.Matches(PasswordProof.FromJoiner(key, attackerAsHost.Binding), proof), Is.True);
            Assert.That(PasswordProof.Matches(PasswordProof.FromJoiner(key, host.Binding), proof), Is.False);
            PlayerIdentity player = PlayerIdentity.Create();
            Assert.That(PlayerIdentity.Verify(player.PublicKey, player.Sign(joiner.Binding), host.Binding), Is.Null);
            Assert.That(attackerAsJoiner.Binding, Is.EqualTo(host.Binding));
        }
    }

    public class PasswordProofTest
    {
        [Test]
        public void OnlyTheSamePasswordOnTheSameConnectionFits()
        {
            byte[] salt = new byte[16];
            byte[] binding = new byte[32];
            byte[] key = PasswordProof.MakeKey("secret", salt);
            byte[] proof = PasswordProof.FromJoiner(key, binding);
            Assert.That(PasswordProof.Matches(PasswordProof.FromJoiner(PasswordProof.MakeKey("secret", salt), binding), proof), Is.True);
            Assert.That(PasswordProof.Matches(PasswordProof.FromJoiner(PasswordProof.MakeKey("Secret", salt), binding), proof), Is.False);
            Assert.That(PasswordProof.Matches(PasswordProof.FromHost(key, binding), proof), Is.False, "the host's own proof can't be sent back to it");
            Assert.That(PasswordProof.Matches(proof, null), Is.False);
            Assert.That(PasswordProof.Matches(proof, new byte[0]), Is.False);
        }
    }
}
