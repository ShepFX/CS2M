using System;
using System.Collections.Generic;
using System.Diagnostics;
using CS2M.Commands.Data.Internal;
using LiteNetLib;

namespace CS2M.Networking
{
    /// <summary>
    ///     Host: sends the saved city to one player, a little every frame.
    ///     LiteNetLib keeps at most 64 packets per channel on their way, which over the internet is far less than
    ///     most connections can carry (1.3 MB/s at 50 ms), so the slices are spread over several channels.
    ///     LiteNetLib doesn't slow down for a full connection, and filling it would hold up the edits and cursors
    ///     that share it. So it starts with one channel and only adds another while that makes it faster.
    /// </summary>
    public class WorldUpload
    {
        /// <summary>
        ///     ReliableUnordered channels used for one city. Only the city uses that delivery method.
        /// </summary>
        public const int MaxLanes = CommandPolicy.ChannelsCount;

        // Slices waiting in each channel: enough to last through a slow frame, without copying the whole city
        // into the send queue at once
        private const int QueuedPerLane = 512;

        private const double MeasureSeconds = 1;

        // Another channel is worth it when it adds at least this much of what each one carried before
        private const double WorthIt = 0.5;

        // Until the next try after another channel wasn't
        private const double RetrySeconds = 20;

        private readonly NetPeer _peer;
        private readonly IReadOnlyList<byte[]> _slices;
        private readonly int _transfer;
        private readonly int _totalBytes;
        private readonly Func<WorldTransferCommand, byte, byte[]> _seal;
        private int _next;
        private int _offset;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private int _lanes = 1;
        private bool _added;
        private double _measuredAt;
        private double _retryAt;
        private int _sentBefore;
        private double _rate;

        /// <param name="peer">The player.</param>
        /// <param name="slices">The city.</param>
        /// <param name="totalBytes">Its size.</param>
        /// <param name="transfer">The number of this transfer.</param>
        /// <param name="seal">Serializes a slice and encrypts it for this player and the given channel.</param>
        public WorldUpload(NetPeer peer, IReadOnlyList<byte[]> slices, int totalBytes, int transfer,
            Func<WorldTransferCommand, byte, byte[]> seal)
        {
            _peer = peer;
            _slices = slices;
            _totalBytes = totalBytes;
            _transfer = transfer;
            _seal = seal;
        }

        public NetPeer Peer => _peer;

        /// <summary>
        ///     Tops up the send queue. True once every slice is in it.
        /// </summary>
        /// <param name="maxLanes">How many channels this player may use now, from 1 to <see cref="MaxLanes" />.</param>
        public bool Pump(int maxLanes)
        {
            Measure(maxLanes);
            for (byte lane = 0; lane < _lanes; lane++)
            {
                int room = QueuedPerLane - _peer.GetPacketsCountInReliableQueue(lane, false);
                for (; room > 0 && _next < _slices.Count; room--)
                {
                    byte[] slice = _slices[_next++];
                    _peer.Send(_seal(new WorldTransferCommand
                    {
                        SenderId = NetworkInterface.HostPlayerId,
                        Transfer = _transfer,
                        TotalBytes = _totalBytes,
                        Offset = _offset,
                        WorldSlice = slice
                    }, lane), lane, DeliveryMethod.ReliableUnordered);
                    _offset += slice.Length;
                }
            }

            return _next == _slices.Count;
        }

        private void Measure(int maxLanes)
        {
            if (_lanes > maxLanes)
            {
                _lanes = maxLanes;
                _added = false;
            }

            double now = _clock.Elapsed.TotalSeconds;
            if (now - _measuredAt < MeasureSeconds)
            {
                return;
            }

            int sent = _next;
            for (byte lane = 0; lane < MaxLanes; lane++)
            {
                sent -= _peer.GetPacketsCountInReliableQueue(lane, false);
            }

            double rate = (sent - _sentBefore) / (now - _measuredAt);
            if (_added && rate < _rate * (1 + WorthIt / (_lanes - 1)))
            {
                _lanes--;
                _added = false;
                _retryAt = now + RetrySeconds;
            }
            else
            {
                _added = _lanes < maxLanes && now >= _retryAt;
                _lanes += _added ? 1 : 0;
            }

            _rate = rate;
            _sentBefore = sent;
            _measuredAt = now;
        }
    }
}
