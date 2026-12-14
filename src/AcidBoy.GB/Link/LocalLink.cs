using AcidBoy.Core;

namespace AcidBoy.GB.Link;

/// <summary>
/// A cable between two consoles emulated in the same process, of any family with a link port (both ends the same
/// family). Transfers are exchanged instantly, so the caller only has to keep both consoles running close together
/// in time (small slices, <c>LinkStepping.RunLocalFrame</c>). The parent is player 0, the child player 1.
/// </summary>
public sealed class LocalLink
{
    private readonly End _parent, _child;

    public LocalLink(ILinkPort parent, ILinkPort child)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);
        if (ReferenceEquals(parent, child)) throw new ArgumentException("A cable needs two consoles", nameof(child));
        _parent = new End(parent, child);
        _child = new End(child, parent);
        parent.PlayerId = 0;
        child.PlayerId = 1;
        parent.Cable = _parent;
        child.Cable = _child;
    }

    public ILinkPort Parent => _parent.Self;
    public ILinkPort Child => _child.Self;

    /// <summary>Unplugs the cable from both consoles.</summary>
    public void Disconnect()
    {
        _parent.Self.Disconnect(_parent);
        _child.Self.Disconnect(_child);
    }

    // The reply is set from inside the starting console's TransferStarted, so ports must accept SetReply re-entrantly.
    private sealed class End(ILinkPort self, ILinkPort partner) : ILinkCable
    {
        public ILinkPort Self { get; } = self;

        public void TransferStarted(LinkWord data) => Self.SetReply(partner.Receive(data));
    }
}
