namespace LibOpus.Interop;

/// <summary>Whether an encoder adds in-band forward error correction (<c>OPUS_SET_INBAND_FEC</c>).</summary>
public enum OpusInbandFec
{
    /// <summary>None (the default).</summary>
    Off = 0,

    /// <summary>
    /// On: past a high enough expected loss, the encoder switches to SILK even at high rates, so the
    /// redundancy can be carried.
    /// </summary>
    On = 1,

    /// <summary>On, without switching music to SILK for it.</summary>
    OnWithoutSilkSwitch = 2,
}
