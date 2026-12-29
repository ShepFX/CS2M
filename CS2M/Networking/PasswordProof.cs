using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Utilities;

namespace CS2M.Networking
{
    /// <summary>
    ///     Shows the other side that this one knows the session's password, without sending it. A proof only holds on
    ///     the connection it was made for (<see cref="SecureLink.Binding" />), so it can't be passed on either.
    /// </summary>
    public static class PasswordProof
    {
        // Makes guessing a password from a proof slow: about 0.2 seconds each here
        private const int Iterations = 100000;

        public const int Size = 32;

        /// <summary>
        ///     The key the proofs are made with. Slow on purpose; not for the main thread while playing.
        /// </summary>
        public static byte[] MakeKey(string password, byte[] salt)
        {
            var generator = new Pkcs5S2ParametersGenerator(new Sha256Digest());
            generator.Init(Encoding.UTF8.GetBytes(password), salt, Iterations);
            return ((KeyParameter)generator.GenerateDerivedMacParameters(Size * 8)).GetKey();
        }

        public static byte[] FromJoiner(byte[] key, byte[] binding) => Make(key, binding, "CS2M joiner");

        public static byte[] FromHost(byte[] key, byte[] binding) => Make(key, binding, "CS2M host");

        /// <summary>
        ///     Compares in the same time wherever the two differ. False when either is missing.
        /// </summary>
        public static bool Matches(byte[] expected, byte[] given) =>
            expected != null && given != null && expected.Length == given.Length && Arrays.FixedTimeEquals(expected, given);

        private static byte[] Make(byte[] key, byte[] binding, string side)
        {
            var mac = new HMac(new Sha256Digest());
            mac.Init(new KeyParameter(key));
            byte[] label = Encoding.ASCII.GetBytes(side);
            mac.BlockUpdate(label, 0, label.Length);
            mac.BlockUpdate(binding, 0, binding.Length);
            var proof = new byte[mac.GetMacSize()];
            mac.DoFinal(proof, 0);
            return proof;
        }
    }
}
