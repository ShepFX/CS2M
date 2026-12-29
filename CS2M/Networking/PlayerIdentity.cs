using System;
using System.IO;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities;
using Org.BouncyCastle.Utilities.Encoders;

namespace CS2M.Networking
{
    /// <summary>
    ///     This install's own key, made the first time it's needed. Hosts recognise a player by it, whatever name or
    ///     address they join with. The key stays on this PC: a host only gets the public half and a signature that is
    ///     worthless to anyone else.
    ///     No game types here, so it can be tested without the game.
    /// </summary>
    public class PlayerIdentity
    {
        private static readonly byte[] Label = Encoding.ASCII.GetBytes("CS2M player 1");

        private readonly Ed25519PrivateKeyParameters _key;

        private PlayerIdentity(Ed25519PrivateKeyParameters key)
        {
            _key = key;
            PublicKey = key.GeneratePublicKey().GetEncoded();
        }

        public byte[] PublicKey { get; }

        public static PlayerIdentity Create() => new PlayerIdentity(new Ed25519PrivateKeyParameters(new SecureRandom()));

        /// <summary>
        ///     Reads the key from a file, or makes one and saves it there. When the file can't be read or written, the
        ///     key only lasts until the game closes and <paramref name="problem" /> says why.
        /// </summary>
        public static PlayerIdentity LoadOrCreate(string path, out string problem)
        {
            problem = null;
            try
            {
                if (File.Exists(path) && Parse(File.ReadAllText(path)) is { } saved)
                {
                    return saved;
                }
            }
            catch (Exception e)
            {
                // There may be a good key in it, so leave the file alone
                problem = e.GetType().Name;
                return Create();
            }

            PlayerIdentity identity = Create();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, Convert.ToBase64String(identity._key.GetEncoded()));
            }
            catch (Exception e)
            {
                problem = e.GetType().Name;
            }

            return identity;
        }

        private static PlayerIdentity Parse(string text)
        {
            try
            {
                byte[] key = Convert.FromBase64String(text.Trim());
                return key.Length == Ed25519PrivateKeyParameters.KeySize
                    ? new PlayerIdentity(new Ed25519PrivateKeyParameters(key, 0))
                    : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }

        /// <summary>
        ///     Proves to the host at the other end of a connection that this is the install with this key.
        /// </summary>
        public byte[] Sign(byte[] binding)
        {
            var signer = new Ed25519Signer();
            signer.Init(true, _key);
            signer.BlockUpdate(Label, 0, Label.Length);
            signer.BlockUpdate(binding, 0, binding.Length);
            return signer.GenerateSignature();
        }

        /// <summary>
        ///     Host: the id of the player who signed, or null when the signature isn't good for this connection.
        /// </summary>
        public static string Verify(byte[] publicKey, byte[] signature, byte[] binding)
        {
            if (publicKey == null || publicKey.Length != Ed25519PublicKeyParameters.KeySize || signature == null ||
                signature.Length != Ed25519PrivateKeyParameters.SignatureSize || binding == null)
            {
                return null;
            }

            try
            {
                var signer = new Ed25519Signer();
                signer.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
                signer.BlockUpdate(Label, 0, Label.Length);
                signer.BlockUpdate(binding, 0, binding.Length);
                return signer.VerifySignature(signature) ? IdOf(publicKey) : null;
            }
            catch (ArgumentException)
            {
                // Not a key at all
                return null;
            }
        }

        /// <summary>
        ///     A shorter name for a public key: 32 hexadecimal digits.
        /// </summary>
        public static string IdOf(byte[] publicKey)
        {
            var digest = new Sha256Digest();
            digest.BlockUpdate(publicKey, 0, publicKey.Length);
            var hash = new byte[digest.GetDigestSize()];
            digest.DoFinal(hash, 0);
            return Hex.ToHexString(Arrays.CopyOfRange(hash, 0, 16));
        }
    }
}
