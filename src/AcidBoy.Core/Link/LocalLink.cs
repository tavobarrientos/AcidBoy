namespace AcidBoy.Core.Link;

/// <summary>
/// A cable between two consoles emulated in the same process. Transfers are exchanged instantly,
/// so the caller only has to keep both consoles running close together in time (small slices).
/// </summary>
public sealed class LocalLink
{
    private readonly End _a, _b;

    public LocalLink(Serial a, Serial b)
    {
        _a = new End(a);
        _b = new End(b);
        _a.Partner = b;
        _b.Partner = a;
        a.Link = _a;
        b.Link = _b;
    }

    public Serial A => _a.Self;
    public Serial B => _b.Self;

    /// <summary>Unplugs the cable from both consoles.</summary>
    public void Disconnect()
    {
        _a.Self.Disconnect(_a);
        _b.Self.Disconnect(_b);
    }

    private sealed class End(Serial self) : ISerialLink
    {
        public Serial Self { get; } = self;
        public Serial? Partner { get; set; }

        public void TransferStarted(byte data) => Self.SetReply(Partner!.ReceiveFromMaster(data));
    }
}
