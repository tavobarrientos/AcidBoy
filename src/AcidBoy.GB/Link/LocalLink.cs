using AcidBoy.Core;

namespace AcidBoy.GB.Link;

/// <summary>
/// A cable between two consoles emulated in the same process, of any family with a link port (both ends the same
/// family). The parent is player 0, the child player 1. The caller keeps both consoles running close together in
/// time (small slices, <c>LinkStepping.RunLocalFrame</c>, which calls <see cref="RunFrame"/>).
/// <para>
/// Game Boy consoles exchange bytes instantly, whatever cycle the partner is on, as they always have. Other consoles
/// keep time (<see cref="KeepsTime"/>): a word reaches the partner at the cycle it was sent, so before it is handed
/// over the partner runs up to that cycle when it is behind. A GBA in Multiplayer mode needs it: Pokémon Emerald sends
/// a word every ~18,700 cycles, less than a slice, and a child that got two at once would lose one.
/// </para>
/// </summary>
public sealed class LocalLink
{
    private readonly End _parent, _child;

    /// <summary>
    /// The child's <see cref="ILinkPort.Cycles"/> minus the parent's at the same moment. It grows when a word finds the
    /// child already past the parent's cycle (an immediate DMA runs in one go and can carry it ~8,000 cycles over a
    /// slice): the child's clock is then taken to be that much later, so the next word keeps the parent's spacing
    /// instead of arriving early and overwriting the last one before the game reads it.
    /// </summary>
    private long _offset;

    /// <summary>True while one console runs inside the other's transfer: it must not be caught up in turn.</summary>
    private bool _catchingUp;

    public LocalLink(ILinkPort parent, ILinkPort child)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);
        if (ReferenceEquals(parent, child)) throw new ArgumentException("A cable needs two consoles", nameof(child));
        _parent = new End(this, parent, child);
        _child = new End(this, child, parent);
        KeepsTime = parent is not GameBoy;
        _offset = child.Cycles - parent.Cycles;
        parent.PlayerId = 0;
        child.PlayerId = 1;
        parent.Cable = _parent;
        child.Cable = _child;
    }

    public ILinkPort Parent => _parent.Self;
    public ILinkPort Child => _child.Self;

    /// <summary>True when words reach the partner at the cycle they were sent (every console but the Game Boy).</summary>
    public bool KeepsTime { get; }

    /// <summary>The cable plugged into <paramref name="port"/>, if it is a local one.</summary>
    public static LocalLink? Of(ILinkPort port) => port.Cable is End end ? end.Link : null;

    /// <summary>
    /// Emulates one frame of both consoles in <paramref name="slices"/> slices. Game Boys run the same cycles in turn,
    /// <paramref name="first"/> first; otherwise the parent runs each slice and the child follows it to the same time.
    /// </summary>
    public void RunFrame(ILinkPort first, int slices)
    {
        ILinkPort parent = Parent, child = Child;
        long slice = parent.CyclesPerFrame / slices;
        if (!KeepsTime)
        {
            ILinkPort second = ReferenceEquals(first, parent) ? child : parent;
            for (int i = 0; i < slices; i++)
            {
                first.RunCycles(slice);
                second.RunCycles(slice);
            }
            return;
        }
        for (int i = 0; i < slices; i++)
        {
            parent.RunCycles(slice);
            CatchUp(child, parent.Cycles + _offset);
        }
    }

    /// <summary>Unplugs the cable from both consoles.</summary>
    public void Disconnect()
    {
        _parent.Self.Disconnect(_parent);
        _child.Self.Disconnect(_child);
    }

    /// <summary>Runs <paramref name="port"/> to <paramref name="cycle"/> if it is behind it.</summary>
    private void CatchUp(ILinkPort port, long cycle)
    {
        long behind = cycle - port.Cycles;
        if (behind <= 0 || _catchingUp) return;
        _catchingUp = true;
        try
        {
            port.RunCycles(behind);
        }
        finally
        {
            _catchingUp = false;
        }
    }

    private void Deliver(End from, ILinkPort partner, LinkWord data)
    {
        if (KeepsTime)
        {
            if (ReferenceEquals(from, _parent))
            {
                long due = from.Self.Cycles + _offset;
                CatchUp(partner, due);
                if (partner.Cycles > due) _offset += partner.Cycles - due; // the child ran past it: it arrives late
            }
            else
            {
                CatchUp(partner, from.Self.Cycles - _offset); // the parent runs first, so it is rarely behind
            }
        }
        from.Self.SetReply(partner.Receive(data));
    }

    // The reply is set from inside the starting console's TransferStarted, so ports must accept SetReply re-entrantly.
    private sealed class End(LocalLink link, ILinkPort self, ILinkPort partner) : ILinkCable
    {
        public LocalLink Link { get; } = link;
        public ILinkPort Self { get; } = self;

        public void TransferStarted(LinkWord data) => Link.Deliver(this, partner, data);
    }
}
