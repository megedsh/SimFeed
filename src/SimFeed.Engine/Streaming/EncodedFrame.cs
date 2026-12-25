namespace SimFeed.Engine.Streaming;

/// <summary>One H.264 picture. A key frame starts with its parameter sets, so a viewer can begin there.</summary>
/// <param name="Units">The NAL units, without start codes.</param>
/// <param name="AnnexB">The same units with start codes, in one piece.</param>
/// <param name="Timestamp">In units of 1/90000 second, as RTP uses.</param>
public sealed record EncodedFrame(List<ReadOnlyMemory<byte>> Units, byte[] AnnexB, uint Timestamp, bool IsKey, byte[] Sps, byte[] Pps);

/// <summary>Someone who receives the video of one camera. RTSP and WebRTC each have their own kind.</summary>
public interface IVideoViewer
{
    /// <summary>How many people this stands for. The camera stops some time after everyone has left.</summary>
    int Count { get; }
    /// <summary>Called from the encoder's thread, one frame at a time. Must not wait.</summary>
    void Send(EncodedFrame frame);
    /// <summary>The next frame is a key frame with other parameter sets, because the video settings changed.</summary>
    void Changed();
    /// <summary>The camera stopped: its mount was removed, or nobody was watching.</summary>
    void Ended();
}
