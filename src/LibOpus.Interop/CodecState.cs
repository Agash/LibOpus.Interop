using System.Runtime.InteropServices;

namespace LibOpus.Interop;

// A native encoder, decoder or other state: owned, and freed with its own function, or borrowed from inside another
// one, which it keeps alive.
internal sealed class CodecState : SafeHandle
{
    private readonly Action<nint>? _free;
    private readonly CodecState? _owner;
    private List<SafeHandle>? _weights;

    public CodecState(nint state, Action<nint> free)
        : base(0, ownsHandle: true)
    {
        _free = free;
        SetHandle(state);
    }

    public CodecState(nint state, CodecState owner)
        : base(0, ownsHandle: true)
    {
        bool added = false;
        owner.DangerousAddRef(ref added);
        _owner = owner;
        SetHandle(state);
    }

    public override bool IsInvalid => handle == 0;

    // The state for one call: neither a finalizer nor a Dispose on another thread frees it before the lease ends.
    public Lease Use() => new(this);

    // libopus keeps pointers into the weights it was given, so they live as long as the state that holds them.
    public void Keep(SafeHandle weights)
    {
        if (_owner is not null)
        {
            _owner.Keep(weights);
            return;
        }

        _weights ??= [];
        if (!_weights.Contains(weights))
        {
            bool added = false;
            weights.DangerousAddRef(ref added);
            _weights.Add(weights);
        }
    }

    protected override bool ReleaseHandle()
    {
        _free?.Invoke(handle);
        foreach (SafeHandle weights in _weights ?? [])
        {
            weights.DangerousRelease();
        }

        _owner?.DangerousRelease();
        return true;
    }

    public readonly ref struct Lease
    {
        private readonly CodecState _state;

        public Lease(CodecState state)
        {
            bool added = false;
            state.DangerousAddRef(ref added);
            _state = state;
        }

        public nint Pointer => _state.handle;

        public void Dispose() => _state.DangerousRelease();
    }
}
