using System;
using System.Collections.Generic;
using System.Text;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities;

namespace CS2M.Networking
{
    /// <summary>
    ///     Which message may follow another on the same stream.
    /// </summary>
    public enum MessageOrder
    {
        /// <summary>Every one arrives, in order.</summary>
        Each,

        /// <summary>Older ones are left out on purpose.</summary>
        Newest,

        /// <summary>In any order, but none twice.</summary>
        Any
    }

    /// <summary>
    ///     Encrypts what one connection carries: X25519 with new keys for every connection, then ChaCha20-Poly1305.
    ///     Nothing but the three handshake messages is ever sent or read in the clear.
    ///
    ///     Joiner to host: a hash of the joiner's key. Host to joiner: the host's key and the password salt. Joiner
    ///     to host: the joiner's key. Because the joiner is bound to its key before it sees the host's, someone in
    ///     between can't search for keys that give both sides the same <see cref="Code" />.
    ///
    ///     The keys alone don't say who is at the other end. That is what <see cref="Binding" /> is for: the password
    ///     proofs (<see cref="PasswordProof" />) and the player's signature (<see cref="PlayerIdentity" />) cover it, so
    ///     they're worthless on any other connection.
    ///     No game or LiteNetLib types here, so it can be tested without them. Main thread only.
    /// </summary>
    public class SecureLink
    {
        /// <summary>
        ///     Bytes <see cref="Seal" /> adds: the message number and the authentication tag.
        /// </summary>
        public const int Overhead = NumberSize + TagSize;

        public const int SaltSize = 16;

        private const int NumberSize = 4;
        private const int TagSize = 16;
        private const int KeySize = 32;
        private const int HeaderSize = 4;
        private const int NonceSize = 12;

        // 0xC1 is the one byte that never starts a MessagePack message, so versions without encryption can be told apart
        private const byte Magic0 = 0xC1;
        private const byte Magic1 = (byte)'S';
        private const byte Version = 1;

        private const byte JoinerCommit = 1;
        private const byte HostKey = 2;
        private const byte JoinerKey = 3;

        // 32 letters and digits that can't be mistaken for each other when read out loud
        private const string CodeLetters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

        private static readonly SecureRandom Random = new SecureRandom();

        private readonly bool _host;
        private readonly X25519PrivateKeyParameters _private;
        private readonly byte[] _public;
        private byte[] _commit;

        private KeyParameter _sendKey;
        private KeyParameter _receiveKey;
        private readonly ChaCha20Poly1305 _sender = new ChaCha20Poly1305();
        private readonly ChaCha20Poly1305 _receiver = new ChaCha20Poly1305();
        private readonly byte[] _nonce = new byte[NonceSize];
        private readonly Dictionary<byte, uint> _sent = new Dictionary<byte, uint>();
        private readonly Dictionary<byte, Received> _received = new Dictionary<byte, Received>();

        private SecureLink(bool host, byte[] salt)
        {
            _host = host;
            _private = new X25519PrivateKeyParameters(Random);
            _public = _private.GeneratePublicKey().GetEncoded();
            Salt = salt;
        }

        /// <summary>
        ///     Host: one for every connection.
        /// </summary>
        /// <param name="salt">The salt this session's password key was made with.</param>
        public static SecureLink ForHost(byte[] salt)
        {
            if (salt == null || salt.Length != SaltSize)
            {
                throw new ArgumentException("Wrong salt size", nameof(salt));
            }

            return new SecureLink(true, salt);
        }

        /// <summary>
        ///     Joiner: starts the handshake with <paramref name="hello" />.
        /// </summary>
        public static SecureLink ForJoiner(out byte[] hello)
        {
            var link = new SecureLink(false, null);
            hello = Message(JoinerCommit, Sha256(link._public));
            return link;
        }

        public static byte[] NewSalt()
        {
            var salt = new byte[SaltSize];
            Random.NextBytes(salt);
            return salt;
        }

        /// <summary>
        ///     Whether the handshake is done and messages can be sealed and opened.
        /// </summary>
        public bool Ready { get; private set; }

        /// <summary>
        ///     Joiner: the host's password salt, once <see cref="Ready" />.
        /// </summary>
        public byte[] Salt { get; private set; }

        /// <summary>
        ///     Unique to this connection and the same on both sides, unless someone sits in between.
        /// </summary>
        public byte[] Binding { get; private set; }

        /// <summary>
        ///     A short form of the same for people to compare, such as "K7Q-F2M".
        /// </summary>
        public string Code { get; private set; }

        /// <summary>
        ///     Whether this is a handshake message of any version.
        /// </summary>
        public static bool IsHandshake(byte[] data) =>
            data.Length >= HeaderSize && data[0] == Magic0 && data[1] == Magic1;

        /// <summary>
        ///     Takes the next handshake message. False when it isn't the one expected: the connection is no use then.
        /// </summary>
        /// <param name="data">The message.</param>
        /// <param name="reply">What to send back, or null.</param>
        public bool Handshake(byte[] data, out byte[] reply)
        {
            reply = null;
            if (Ready || !IsHandshake(data) || data[2] != Version)
            {
                return false;
            }

            byte type = data[3];
            byte[] body = Arrays.CopyOfRange(data, HeaderSize, data.Length);
            if (_host && type == JoinerCommit && _commit == null && body.Length == KeySize)
            {
                _commit = body;
                reply = Message(HostKey, _public, Salt);
                return true;
            }

            if (_host && type == JoinerKey && _commit != null && body.Length == KeySize)
            {
                return Arrays.FixedTimeEquals(_commit, Sha256(body)) && Agree(body, body, _public);
            }

            if (!_host && type == HostKey && body.Length == KeySize + SaltSize)
            {
                byte[] hostKey = Arrays.CopyOfRange(body, 0, KeySize);
                Salt = Arrays.CopyOfRange(body, KeySize, body.Length);
                if (!Agree(hostKey, _public, hostKey))
                {
                    return false;
                }

                reply = Message(JoinerKey, _public);
                return true;
            }

            return false;
        }

        private bool Agree(byte[] theirs, byte[] joinerKey, byte[] hostKey)
        {
            var secret = new byte[KeySize];
            try
            {
                var agreement = new X25519Agreement();
                agreement.Init(_private);
                agreement.CalculateAgreement(new X25519PublicKeyParameters(theirs, 0), secret, 0);
            }
            catch (InvalidOperationException)
            {
                // A key that gives the same result with any other one
                return false;
            }

            byte[] transcript = Sha256(Encoding.ASCII.GetBytes("CS2M link 1"), joinerKey, hostKey, Salt);
            var hkdf = new HkdfBytesGenerator(new Sha256Digest());
            hkdf.Init(new HkdfParameters(secret, transcript, Encoding.ASCII.GetBytes("CS2M link keys")));
            KeyParameter fromJoiner = new KeyParameter(Next(hkdf, KeySize));
            KeyParameter fromHost = new KeyParameter(Next(hkdf, KeySize));
            _sendKey = _host ? fromHost : fromJoiner;
            _receiveKey = _host ? fromJoiner : fromHost;
            Binding = Next(hkdf, 32);

            var code = new StringBuilder();
            foreach (byte b in Next(hkdf, 6))
            {
                code.Append(code.Length == 3 ? "-" : "").Append(CodeLetters[b % CodeLetters.Length]);
            }

            Code = code.ToString();
            Arrays.Fill(secret, 0);
            Ready = true;
            return true;
        }

        /// <summary>
        ///     Encrypts a message. Messages of one stream must be sent in the order they were sealed.
        /// </summary>
        /// <param name="message">What to send.</param>
        /// <param name="stream">A number for the way it is sent; each is counted by itself. The same on both sides.</param>
        public byte[] Seal(byte[] message, byte stream)
        {
            if (!Ready)
            {
                throw new InvalidOperationException("The connection isn't encrypted yet");
            }

            _sent.TryGetValue(stream, out uint number);
            if (number == uint.MaxValue)
            {
                throw new InvalidOperationException("Too many messages on one connection");
            }

            _sent[stream] = number + 1;
            var data = new byte[message.Length + Overhead];
            WriteNumber(data, 0, number);
            SetNonce(stream, number);
            _sender.Init(true, new ParametersWithIV(_sendKey, _nonce));
            int done = _sender.ProcessBytes(message, 0, message.Length, data, NumberSize);
            _sender.DoFinal(data, NumberSize + done);
            return data;
        }

        /// <summary>
        ///     Decrypts a message. Null when it was changed, repeated, doesn't follow the one before it or was sent
        ///     another way.
        /// </summary>
        public byte[] Open(byte[] data, int offset, int length, byte stream, MessageOrder order)
        {
            if (!Ready || length < Overhead)
            {
                return null;
            }

            uint number = ReadNumber(data, offset);
            Received received = ReceivedOn(stream);
            if (!received.Fits(order, number))
            {
                return null;
            }

            var message = new byte[length - Overhead];
            SetNonce(stream, number);
            try
            {
                _receiver.Init(false, new ParametersWithIV(_receiveKey, _nonce));
                int done = _receiver.ProcessBytes(data, offset + NumberSize, length - NumberSize, message, 0);
                _receiver.DoFinal(message, done);
            }
            catch (InvalidCipherTextException)
            {
                return null;
            }

            received.Add(number);
            return message;
        }

        /// <summary>
        ///     Counts a message that was dropped without opening it, so the next one still fits.
        /// </summary>
        public void Skip(byte[] data, int offset, int length, byte stream, MessageOrder order)
        {
            Received received = ReceivedOn(stream);
            if (order == MessageOrder.Each && length >= Overhead &&
                received.Fits(order, ReadNumber(data, offset)))
            {
                received.Add(ReadNumber(data, offset));
            }
        }

        private Received ReceivedOn(byte stream)
        {
            if (!_received.TryGetValue(stream, out Received received))
            {
                _received[stream] = received = new Received();
            }

            return received;
        }

        private void SetNonce(byte stream, uint number)
        {
            _nonce[0] = stream;
            WriteNumber(_nonce, NonceSize - NumberSize, number);
        }

        private static void WriteNumber(byte[] data, int offset, uint number)
        {
            for (int i = 0; i < NumberSize; i++)
            {
                data[offset + i] = (byte)(number >> (8 * i));
            }
        }

        private static uint ReadNumber(byte[] data, int offset) =>
            (uint)(data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16) | (data[offset + 3] << 24));

        private static byte[] Next(HkdfBytesGenerator hkdf, int size)
        {
            var bytes = new byte[size];
            hkdf.GenerateBytes(bytes, 0, size);
            return bytes;
        }

        private static byte[] Message(byte type, params byte[][] parts) =>
            Arrays.Concatenate(new[] { Magic0, Magic1, Version, type }, Arrays.ConcatenateAll(parts));

        private static byte[] Sha256(params byte[][] parts)
        {
            var digest = new Sha256Digest();
            foreach (byte[] part in parts)
            {
                digest.BlockUpdate(part, 0, part.Length);
            }

            var hash = new byte[digest.GetDigestSize()];
            digest.DoFinal(hash, 0);
            return hash;
        }

        /// <summary>
        ///     Which message numbers arrived on one stream.
        /// </summary>
        private class Received
        {
            // LiteNetLib has at most 64 packets of a channel on their way, so later ones are never this far ahead
            private const int Window = 1024;

            private readonly ulong[] _seen = new ulong[Window / 64];

            // One past the highest number that arrived
            private long _next;

            public bool Fits(MessageOrder order, uint number)
            {
                switch (order)
                {
                    case MessageOrder.Each:
                        return number == _next;
                    case MessageOrder.Newest:
                        return number >= _next;
                    default:
                        return number >= _next ||
                               (_next - number <= Window && (_seen[Word(number)] & Bit(number)) == 0);
                }
            }

            public void Add(uint number)
            {
                if (number >= _next)
                {
                    if (number - _next >= Window)
                    {
                        Array.Clear(_seen, 0, _seen.Length);
                    }
                    else
                    {
                        for (long passed = _next; passed < number; passed++)
                        {
                            _seen[Word(passed)] &= ~Bit(passed);
                        }
                    }

                    _next = (long)number + 1;
                }

                _seen[Word(number)] |= Bit(number);
            }

            private static int Word(long number) => (int)(number % Window / 64);

            private static ulong Bit(long number) => 1UL << (int)(number % 64);
        }
    }
}
