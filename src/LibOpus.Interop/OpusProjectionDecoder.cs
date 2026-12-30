#pragma warning disable IDE0380 // The modifier makes the callers vouch for what they pass (see the safety notes); the rule only looks at the body.
using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>
/// A decoder for the packets of an <see cref="OpusProjectionEncoder"/> (libopus <c>OpusProjectionDecoder</c>), which gives
/// the ambisonics channels back. Set <see cref="OpusPcmDecoder.Gain"/> to the encoder's
/// <see cref="OpusProjectionEncoder.DemixingGain"/>.
/// </summary>
public sealed class OpusProjectionDecoder : OpusPcmDecoder
{
    /// <summary>Creates a decoder.</summary>
    /// <param name="sampleRate">
    /// The output's rate: 8000, 12000, 16000, 24000, 48000 or 96000 Hz, whatever the encoder's was.
    /// </param>
    /// <param name="mapping">The encoder's streams and matrix.</param>
    /// <exception cref="OpusException">libopus refused the arguments.</exception>
    public OpusProjectionDecoder(int sampleRate, OpusChannelMapping mapping)
        : base(Create(sampleRate, mapping), sampleRate, mapping.Channels) => Mapping = mapping;

    /// <summary>The streams and the matrix that unmixes them.</summary>
    public OpusChannelMapping Mapping { get; }

    /// <summary>One stream's own decoder, for what libopus controls only per stream.</summary>
    /// <param name="index">The stream; the coupled ones, which are stereo, come first.</param>
    /// <returns>The decoder inside this one. Disposing it leaves this one as it is.</returns>
    public OpusDecoder GetStream(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Mapping.StreamCount);
        using CodecState.Lease state = State.Use();
        unsafe
        {
            // SAFETY: the lease keeps the state alive, and where the stream's goes is a local.
            Native.OpusDecoder* stream;
            _ = OpusException.ThrowIfError(
                opus_interop_projection_decoder_ctl_get_state(
                    (Native.OpusProjectionDecoder*)state.Pointer,
                    OPUS_MULTISTREAM_GET_DECODER_STATE_REQUEST,
                    index,
                    &stream
                )
            );
            return new OpusDecoder(
                new CodecState((nint)stream, State),
                SampleRate,
                index < Mapping.CoupledStreamCount ? 2 : 1
            );
        }
    }

    /// <inheritdoc/>
    public override void UseModel(OpusModel model)
    {
        for (int stream = 0; stream < Mapping.StreamCount; stream++)
        {
            using OpusDecoder decoder = GetStream(stream);
            decoder.UseModel(model);
        }
    }

    /// <inheritdoc/>
    private protected override unsafe int DecodeFloat(
        nint state,
        byte* packet,
        int packetLength,
        float* pcm,
        int frameSize,
        int redundancy
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_projection_decode_float((Native.OpusProjectionDecoder*)state, packet, packetLength, pcm, frameSize, redundancy));

    /// <inheritdoc/>
    private protected override unsafe int Decode16(
        nint state,
        byte* packet,
        int packetLength,
        short* pcm,
        int frameSize,
        int redundancy
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_projection_decode((Native.OpusProjectionDecoder*)state, packet, packetLength, pcm, frameSize, redundancy));

    /// <inheritdoc/>
    private protected override unsafe int DecodeInt24(
        nint state,
        byte* packet,
        int packetLength,
        int* pcm,
        int frameSize,
        int redundancy
    ) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_projection_decode24((Native.OpusProjectionDecoder*)state, packet, packetLength, pcm, frameSize, redundancy));

    /// <inheritdoc/>
    private protected override unsafe int Control(nint state, int request) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_projection_decoder_ctl((Native.OpusProjectionDecoder*)state, request));

    /// <inheritdoc/>
    private protected override unsafe int ControlSet(nint state, int request, int value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_projection_decoder_ctl_set((Native.OpusProjectionDecoder*)state, request, value));

    /// <inheritdoc/>
    private protected override unsafe int ControlGet(nint state, int request, int* value) =>
        // SAFETY: the caller vouches for the arguments, as the base asks.
        unsafe(opus_interop_projection_decoder_ctl_get((Native.OpusProjectionDecoder*)state, request, value));

    private static CodecState Create(int sampleRate, OpusChannelMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        OpusFormat.Check(sampleRate);
        if (mapping.Family != OpusChannelMapping.ProjectionFamily)
        {
            throw new ArgumentException("The mapping has no demixing matrix.", nameof(mapping));
        }

        unsafe
        {
            // SAFETY: the matrix is pinned and passed with its length, and the error is a local.
            int error;
            fixed (byte* matrix = mapping.DemixingMatrix.Span)
            {
                Native.OpusProjectionDecoder* decoder = opus_projection_decoder_create(
                    sampleRate,
                    mapping.Channels,
                    mapping.StreamCount,
                    mapping.CoupledStreamCount,
                    matrix,
                    mapping.DemixingMatrix.Length,
                    &error
                );
                _ = OpusException.ThrowIfError(error);
                return new CodecState((nint)decoder, Free);
            }
        }
    }

    private static void Free(nint state)
    {
        unsafe
        {
            // SAFETY: the state is a decoder made in Create, freed once by its handle.
            opus_projection_decoder_destroy((Native.OpusProjectionDecoder*)state);
        }
    }
}
