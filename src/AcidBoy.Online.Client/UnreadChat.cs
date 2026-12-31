namespace AcidBoy.Online;

/// <summary>
/// Counts the messages from other players that came while the chat wasn't on screen. The count belongs to one lobby:
/// it starts over in another one.
/// </summary>
internal sealed class UnreadChat
{
    private string? _target;
    private int _count;

    /// <summary>The chat is on screen: nothing counts as unread.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>A line arrived. True if it is an unread message (not the player's own, nor a join or leave notice).</summary>
    public bool Add(ChatMessageDto line, Guid? me)
    {
        if (IsOpen || line.FromId == me || OnlineClient.IsNotice(line)) return false;
        if (line.Target != _target) (_target, _count) = (line.Target, 0);
        _count++;
        return true;
    }

    /// <summary>Unread messages in <paramref name="lobby"/>; none without a lobby.</summary>
    public int In(LobbyDto? lobby) => lobby is not null && lobby.Target == _target ? _count : 0;

    public void Open() => (IsOpen, _count) = (true, 0);

    public void Close() => IsOpen = false;
}
