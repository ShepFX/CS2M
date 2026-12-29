using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Colossal.IO.AssetDatabase;
using Colossal.Serialization.Entities;
using CS2M.Networking;
using Game;
using Game.SceneFlow;
using Game.Serialization;
using Game.Settings;
using HarmonyLib;
using Unity.Jobs;
using Hash128 = Colossal.Hash128;
using Version = Game.Version;

namespace CS2M.Helpers
{
    /// <summary>
    ///     This class implements a byte stream of sliced data packets.
    /// </summary>
    public class SlicedPacketStream : Stream
    {
        private readonly int _sliceLength;
        private readonly byte[] _sliceBuffer;

        private readonly List<byte[]> _slices = new();
        private int _sliceWriteOffset;

        private int _streamLength;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _streamLength;

        public SlicedPacketStream(int sliceLength)
        {
            _sliceLength = sliceLength;
            _sliceBuffer = new byte[_sliceLength];
        }

        public override long Position
        {
            get => throw new NotImplementedException();
            set => throw new NotImplementedException();
        }

        public override void Flush()
        {
            if (_sliceWriteOffset > 0)
            {
                byte[] slice = new byte[_sliceWriteOffset];
                Array.Copy(_sliceBuffer, 0, slice, 0, _sliceWriteOffset);
                _slices.Add(slice);
                _sliceWriteOffset = 0;
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotImplementedException();
        }

        public override void SetLength(long value)
        {
            throw new NotImplementedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotImplementedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (offset + count > buffer.Length)
            {
                return;
            }

            _streamLength += count;
            while (count > 0)
            {
                int sliceRemain = _sliceBuffer.Length - _sliceWriteOffset;
                int addHere = Math.Min(sliceRemain, count);
                Array.Copy(buffer, offset, _sliceBuffer, _sliceWriteOffset, addHere);
                _sliceWriteOffset += addHere;
                offset += addHere;
                count -= addHere;

                if (_sliceWriteOffset == _sliceBuffer.Length)
                {
                    _slices.Add(_sliceBuffer.ToArray());
                    _sliceWriteOffset = 0;
                }
            }
        }

        public List<byte[]> GetSlices()
        {
            return _slices;
        }

        public void Clear()
        {
            _slices.Clear();
            _sliceWriteOffset = 0;
            _sliceWriteOffset = 0;
            _streamLength = 0;
        }
    }

    /// <summary>
    ///     Simple wrapper class around SaveGameData to simulate a save game.
    /// </summary>
    internal class SaveWrapper : SaveGameData
    {
        public SaveWrapper()
        {
            id = Identifier.None;
        }

        public override string ToString()
        {
            return "Multiplayer Save Game";
        }
    }

    public partial class SaveLoadHelper : GameSystemBase
    {
        private SaveGameSystem _saveGameSystem;

        /// <summary>
        ///     Whether the host's city is being loaded right now.
        /// </summary>
        public static bool IsLoading => ReadSystemPatch.Stream != null;

        protected override void OnCreate()
        {
            base.OnCreate();
            _saveGameSystem = World.GetOrCreateSystemManaged<SaveGameSystem>();
            Enabled = false;
        }

        public async Task<SlicedPacketStream> SaveGame(int sliceLength)
        {
            // See GameManager::Save, which also cleans up the memory first. That stops the game for longer in a
            // bigger city and the save doesn't need it, so someone joining doesn't cause it.
            while (_saveGameSystem.Enabled)
            {
                // another save is running, and it needs the main thread to finish
                await Task.Yield();
            }

            var watch = new Stopwatch();
            watch.Start();

            // Disable auto-save so it doesn't collide with our save process
            bool autoSaveEnabled = SharedSettings.instance.general.autoSave;
            SharedSettings.instance.general.autoSave = false;

            try
            {
                // Save game to packet stream
                var stream = new SlicedPacketStream(sliceLength);
                _saveGameSystem.stream = stream;
                _saveGameSystem.context = new Context(Purpose.SaveGame, Version.current, Hash128.Empty);
                Task saving = _saveGameSystem.RunOnce();
                long longestFrame = 0;
                while (!saving.IsCompleted)
                {
                    // Continues in the next frame
                    long before = watch.ElapsedMilliseconds;
                    await Task.Yield();
                    longestFrame = Math.Max(longestFrame, watch.ElapsedMilliseconds - before);
                }

                await saving;
                stream.Flush();

                Log.Info($"Saved the city for joining in {watch.ElapsedMilliseconds} ms, longest frame {longestFrame} ms, " +
                         $"{stream.Length / 1048576f:0.0} MB");
                return stream;
            }
            finally
            {
                // Re-enable autosave if needed
                SharedSettings.instance.general.autoSave = autoSaveEnabled;
            }
        }

        public async Task<bool> LoadGame(WorldDownload data)
        {
            var saveGame = new SaveWrapper();
            ReadSystemPatch.Stream = data;
            AssetDataPatch.OverrideAssetData = true;
            try
            {
                return await GameManager.instance.Load(GameMode.Game, Purpose.LoadGame, saveGame);
            }
            finally
            {
                // Left on after a failed load, these would break every later load
                AssetDataPatch.OverrideAssetData = false;
                ReadSystemPatch.Stream = null;
            }
        }

        protected override void OnUpdate()
        {
            throw new NotImplementedException();
        }
    }

    /// <summary>
    ///     This patch overrides the ReadBytes method that is called while deserializing a save game.
    ///     Instead of loading it from file, the bytes are extracted from our PacketStream.
    /// </summary>
    [HarmonyPatch]
    // ReSharper disable once ClassNeverInstantiated.Global
    internal class ReadSystemPatch
    {
        public static WorldDownload Stream;

        public static unsafe bool Prefix(void* data, int bytes)
        {
            if (Stream == null)
            {
                return true;
            }

            int readBytes = Stream.Read((IntPtr)data, bytes);
            if (readBytes != bytes)
            {
                throw new IOException("Failed to read from multiplayer stream!");
            }

            return false;
        }

        public static IEnumerable<MethodBase> TargetMethods()
        {
            yield return typeof(StreamBinaryReader).GetMethod("ReadBytes",
                new[] { typeof(void).MakePointerType(), typeof(int) });
            yield return typeof(StreamBinaryReader).GetMethod("ReadBytes",
                new[] { typeof(void).MakePointerType(), typeof(int), typeof(JobHandle).MakeByRefType() });
        }
    }

    /// <summary>
    ///     This patch makes our custom SaveWrapper usable without throwing an exception.
    /// </summary>
    [HarmonyPatch(typeof(AssetData))]
    [HarmonyPatch(nameof(AssetData.GetAsyncReadDescriptor))]
    // ReSharper disable once ClassNeverInstantiated.Global
    internal class AssetDataPatch
    {
        public static bool OverrideAssetData;

        // ReSharper disable once InconsistentNaming
        public static bool Prefix(ref AsyncReadDescriptor __result)
        {
            if (!OverrideAssetData)
            {
                return true;
            }

            __result = new AsyncReadDescriptor("Multiplayer", "multiplayer");
            return false;
        }
    }
}
