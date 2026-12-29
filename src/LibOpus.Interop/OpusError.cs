using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>A libopus error code (<c>OPUS_*</c> below zero).</summary>
public enum OpusError
{
    /// <summary>An argument was out of range.</summary>
    BadArgument = OPUS_BAD_ARG,

    /// <summary>The output buffer was too small.</summary>
    BufferTooSmall = OPUS_BUFFER_TOO_SMALL,

    /// <summary>libopus failed internally.</summary>
    InternalError = OPUS_INTERNAL_ERROR,

    /// <summary>The packet was corrupt or not Opus.</summary>
    InvalidPacket = OPUS_INVALID_PACKET,

    /// <summary>The request is not implemented.</summary>
    Unimplemented = OPUS_UNIMPLEMENTED,

    /// <summary>The state was invalid or freed.</summary>
    InvalidState = OPUS_INVALID_STATE,

    /// <summary>Memory could not be allocated.</summary>
    AllocationFailed = OPUS_ALLOC_FAIL,
}
