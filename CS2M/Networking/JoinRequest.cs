using System.Diagnostics;
using LiteNetLib;

namespace CS2M.Networking
{
    /// <summary>
    ///     Host: somebody who passed the join check and waits for the host to let them in. They get nothing of the
    ///     city, the chat or the player list until then.
    /// </summary>
    public class JoinRequest
    {
        public JoinRequest(int id, NetPeer peer, PeerState state, string username)
        {
            Id = id;
            Peer = peer;
            State = state;
            Username = username;
        }

        public int Id { get; }

        public NetPeer Peer { get; }

        public PeerState State { get; }

        public string Username { get; }

        public Stopwatch Since { get; } = Stopwatch.StartNew();
    }

    public enum JoinAnswer
    {
        Refuse = 0,
        Allow = 1,
        Ban = 2
    }
}
