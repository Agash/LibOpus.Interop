using System.Runtime.InteropServices;
using static LibOpus.Interop.Native.Opus;

namespace LibOpus.Interop;

/// <summary>The libopus build the bindings run on.</summary>
public static class OpusLibrary
{
    /// <summary>libopus's version string, such as <c>libopus 1.6.1</c>.</summary>
    // SAFETY: libopus returns a constant, zero-terminated string.
    public static string Version { get; } =
        unsafe(Marshal.PtrToStringUTF8((nint)opus_get_version_string()))!;
}
