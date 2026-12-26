using System;
using System.Linq;
using System.Runtime.InteropServices;
using CS2M.Networking;
using NUnit.Framework;

namespace CS2M.Test
{
    public class WorldDownloadTest
    {
        private static byte[] City(int size)
        {
            var city = new byte[size];
            new Random(1).NextBytes(city);
            return city;
        }

        private static byte[] Slice(byte[] city, int offset, int length) =>
            city.Skip(offset).Take(length).ToArray();

        private static byte[] ReadAll(WorldDownload download, int step)
        {
            var result = new byte[download.TotalBytes];
            IntPtr buffer = Marshal.AllocHGlobal(step);
            try
            {
                int done = 0;
                int read;
                while ((read = download.Read(buffer, step)) > 0)
                {
                    Marshal.Copy(buffer, result, done, read);
                    done += read;
                }

                Assert.That(done, Is.EqualTo(result.Length));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return result;
        }

        [Test]
        public void SlicesInAnyOrder()
        {
            // more than two blocks, and slices that don't line up with them
            const int slice = 13650;
            byte[] city = City(2 * 1024 * 1024 + 777);
            var download = new WorldDownload(city.Length);
            var random = new Random(2);
            int count = (city.Length - 1) / slice + 1;
            foreach (int i in Enumerable.Range(0, count).OrderBy(_ => random.Next()).ToArray())
            {
                Assert.That(download.Complete, Is.False);
                Assert.That(download.Add(i * slice, Slice(city, i * slice, slice)), Is.True);
            }

            Assert.That(download.Complete, Is.True);
            Assert.That(ReadAll(download, 100003).SequenceEqual(city), Is.True);
        }

        [Test]
        public void SlicesThatDoNotFit()
        {
            var download = new WorldDownload(100);
            Assert.That(download.Add(-1, new byte[10]), Is.False);
            Assert.That(download.Add(91, new byte[10]), Is.False);
            Assert.That(download.Add(int.MaxValue, new byte[10]), Is.False);
            Assert.That(download.Add(0, new byte[101]), Is.False);
            Assert.That(download.Add(0, new byte[0]), Is.False);
            Assert.That(download.Add(0, null), Is.False);
            Assert.That(download.ReceivedBytes, Is.Zero);
            Assert.That(download.Add(0, new byte[100]), Is.True);
            Assert.That(download.Add(0, new byte[1]), Is.False);
        }

        [Test]
        public void SizesThatAreNotAllowed()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new WorldDownload(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new WorldDownload(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new WorldDownload(WorldDownload.MaxBytes + 1));
        }
    }
}
