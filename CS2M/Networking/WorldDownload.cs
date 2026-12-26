using System;
using System.Runtime.InteropServices;

namespace CS2M.Networking
{
    /// <summary>
    ///     Joiner: the host's city while it arrives. Its slices come over several channels at once, so in any order;
    ///     each says where it belongs.
    ///     No game types here, so it can be tested without the game.
    /// </summary>
    public class WorldDownload
    {
        /// <summary>
        ///     Largest city we accept from a host.
        /// </summary>
        public const int MaxBytes = 1024 * 1024 * 1024;

        // allocated as slices arrive, so a host that only announces a huge city doesn't cost any memory
        private const int BlockSize = 1024 * 1024;
        private readonly byte[][] _blocks;
        private int _readPosition;

        public WorldDownload(int totalBytes)
        {
            if (totalBytes <= 0 || totalBytes > MaxBytes)
            {
                throw new ArgumentOutOfRangeException(nameof(totalBytes));
            }

            TotalBytes = totalBytes;
            _blocks = new byte[(totalBytes - 1) / BlockSize + 1][];
        }

        public int TotalBytes { get; }

        public int ReceivedBytes { get; private set; }

        public bool Complete => ReceivedBytes == TotalBytes;

        /// <summary>
        ///     Stores a slice. False when it doesn't fit this city.
        /// </summary>
        public bool Add(int offset, byte[] slice)
        {
            if (slice == null || slice.Length == 0 || offset < 0 || slice.Length > TotalBytes - ReceivedBytes ||
                offset > TotalBytes - slice.Length)
            {
                return false;
            }

            for (int done = 0; done < slice.Length;)
            {
                int position = offset + done;
                byte[] block = _blocks[position / BlockSize] ??= new byte[BlockSize];
                int start = position % BlockSize;
                int count = Math.Min(BlockSize - start, slice.Length - done);
                Buffer.BlockCopy(slice, done, block, start, count);
                done += count;
            }

            ReceivedBytes += slice.Length;
            return true;
        }

        /// <summary>
        ///     Copies the next bytes to <paramref name="target" />. Returns how many there were.
        /// </summary>
        public int Read(IntPtr target, int bytes)
        {
            int read = 0;
            while (read < bytes && _readPosition < TotalBytes)
            {
                int start = _readPosition % BlockSize;
                int count = Math.Min(Math.Min(BlockSize - start, TotalBytes - _readPosition), bytes - read);
                byte[] block = _blocks[_readPosition / BlockSize];
                if (block == null)
                {
                    break;
                }

                Marshal.Copy(block, start, IntPtr.Add(target, read), count);
                _readPosition += count;
                read += count;
            }

            return read;
        }
    }
}
