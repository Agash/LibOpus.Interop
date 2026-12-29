using System.Runtime.InteropServices;

namespace LibOpus.Interop;

// Weights in native memory, which libopus reads in place for as long as a state uses them.
internal sealed class ModelWeights : SafeHandle
{
    // The alignment of the records in the file, which the vector code gains from.
    private const int Alignment = 64;

    public ModelWeights(int length)
        : base(0, ownsHandle: true)
    {
        Length = length;
        SetHandle((nint)NativeMemory.AlignedAlloc((nuint)length, Alignment));
    }

    public override bool IsInvalid => handle == 0;

    public int Length { get; }

    public byte* Pointer => (byte*)handle;

    protected override bool ReleaseHandle()
    {
        unsafe
        {
            // SAFETY: the memory is AlignedAlloc's, freed once.
            NativeMemory.AlignedFree((void*)handle);
        }

        return true;
    }
}
