using AcidBoy.Online;

namespace AcidBoy.Tests.Client;

public sealed class UnreadChatTests
{
    private static readonly Guid Me = Guid.NewGuid(), Ana = Guid.NewGuid();

    private static ChatMessageDto Line(Guid from, string target = "channel:general") => new(target, from, "Someone", "hi", DateTimeOffset.UnixEpoch);
    private static LobbyDto Lobby(string target = "channel:general") => new(target, "Lobby", null, null, false, [], []);

    [Fact]
    public void Only_Other_Players_Messages_Count()
    {
        var unread = new UnreadChat();

        Assert.True(unread.Add(Line(Ana), Me));
        Assert.False(unread.Add(Line(Me), Me));
        Assert.False(unread.Add(Line(Guid.Empty), Me)); // a join or leave notice

        Assert.Equal(1, unread.In(Lobby()));
        Assert.Equal(0, unread.In(null));
    }

    [Fact]
    public void Opening_The_Chat_Reads_Everything()
    {
        var unread = new UnreadChat();
        unread.Add(Line(Ana), Me);

        unread.Open();
        Assert.False(unread.Add(Line(Ana), Me));
        Assert.Equal(0, unread.In(Lobby()));

        unread.Close();
        Assert.True(unread.Add(Line(Ana), Me));
        Assert.Equal(1, unread.In(Lobby()));
    }

    [Fact]
    public void Another_Lobby_Starts_Over()
    {
        var unread = new UnreadChat();
        unread.Add(Line(Ana), Me);
        unread.Add(Line(Ana), Me);

        Assert.Equal(0, unread.In(Lobby("room:ABCDEF")));
        unread.Add(Line(Ana, "room:ABCDEF"), Me);
        Assert.Equal(1, unread.In(Lobby("room:ABCDEF")));
        Assert.Equal(0, unread.In(Lobby()));
    }
}
