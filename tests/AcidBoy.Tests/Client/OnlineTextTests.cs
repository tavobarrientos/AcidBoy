using AcidBoy.Online;

namespace AcidBoy.Tests.Client;

public sealed class OnlineTextTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private static readonly AccountDto Me = new(Guid.NewGuid(), "Me", null), Ana = new(Guid.NewGuid(), "Ana", null);

    private static FriendDto Friend(string name, FriendshipStatus status, bool incoming = false, PresenceStatus presence = PresenceStatus.Offline) =>
        new(new AccountDto(Guid.NewGuid(), name, null), status, incoming, presence);

    private static MatchSummaryDto Match(MatchOutcome outcome = MatchOutcome.Undecided, int wins = 0, int losses = 0, TimeSpan? length = null,
        MatchEndReason? reason = null, string title = "TETRIS", string? key = null, params MatchResultDto[] results) =>
        new(Guid.NewGuid(), Ana, true, title, "TETRIS", Start, Start + length, reason, results, key, outcome, wins, losses);

    [Theory]
    [InlineData("Ana: hello", "Ana: hello")]
    [InlineData("Ana: hello!", "Ana: he...")]
    [InlineData("Ana: h\U0001F600 there", "Ana: h...")]
    public void Long_Text_Is_Cut_Between_Characters(string text, string expected) => Assert.Equal(expected, OnlineText.Shorten(text, 10));

    [Fact]
    public void Friend_Requests_Come_Before_The_Online_Count()
    {
        var online = Friend("A", FriendshipStatus.Accepted, presence: PresenceStatus.InMatch);
        var offline = Friend("B", FriendshipStatus.Accepted);
        var sent = Friend("C", FriendshipStatus.Pending);
        var asked = Friend("D", FriendshipStatus.Pending, incoming: true);

        Assert.Equal("0 online", OnlineText.FriendsSummary([]));
        Assert.Equal("1 online", OnlineText.FriendsSummary([online, offline, sent]));
        Assert.Equal("1 request", OnlineText.FriendsSummary([online, asked]));
        Assert.Equal("2 requests", OnlineText.FriendsSummary([asked, online, asked]));
    }

    [Fact]
    public void Friends_Are_Listed_By_What_Needs_Attention()
    {
        FriendDto[] friends =
        [
            Friend("Sent", FriendshipStatus.Pending),
            Friend("Offline", FriendshipStatus.Accepted),
            Friend("zoe", FriendshipStatus.Accepted, presence: PresenceStatus.Online),
            Friend("Bob", FriendshipStatus.Accepted, presence: PresenceStatus.InMatch),
            Friend("Asked", FriendshipStatus.Pending, incoming: true),
        ];

        var ordered = OnlineText.InOrder(friends).ToList();

        Assert.Equal(["Asked", "Bob", "zoe", "Offline", "Sent"], ordered.Select(f => f.Account.DisplayName));
        Assert.Equal(["Wants to be friends", "Linked", "Online", "Offline", "Request sent"], ordered.Select(OnlineText.Status));
    }

    [Theory]
    [InlineData(MatchOutcome.Won, 3, 1, "You won", "3-1")]
    [InlineData(MatchOutcome.Lost, 0, 2, "You lost", "0-2")]
    [InlineData(MatchOutcome.Draw, 0, 0, "Draw", "0-0")]
    [InlineData(MatchOutcome.Undecided, 1, 0, "No winner recorded", "1-0")]
    [InlineData(MatchOutcome.Undecided, 0, 0, "No winner recorded", "")]
    public void Outcomes_And_Scores(MatchOutcome outcome, int wins, int losses, string text, string score)
    {
        var match = Match(outcome, wins, losses);

        Assert.Equal(text, OnlineText.Outcome(match));
        Assert.Equal(score, OnlineText.Score(match));
    }

    [Fact]
    public void Results_Nobody_Confirmed_Leave_No_Verified_Winner() =>
        Assert.Equal("No verified winner", OnlineText.Outcome(Match(results: new MatchResultDto(0, ResultKind.Battle, "{}", false))));

    [Fact]
    public void Matches_Are_Named_By_Their_Key_Then_The_Title()
    {
        Assert.Equal("Tetris", OnlineText.GameName(Match(key: GameKeys.Tetris)));
        Assert.Equal("TETRIS", OnlineText.GameName(Match()));
        Assert.Equal("no game", OnlineText.GameName(Match(title: "")));
    }

    [Fact]
    public void Durations()
    {
        Assert.Equal("in progress", OnlineText.Duration(Match()));
        Assert.Equal("4m 05s", OnlineText.Duration(Match(length: new TimeSpan(0, 4, 5))));
        Assert.Equal("26h 03m", OnlineText.Duration(Match(length: new TimeSpan(26, 3, 5))));
    }

    [Fact]
    public void The_Ending_Says_Who_Left_When_Known()
    {
        MatchDetailDto Detail(MatchEndReason? reason, AccountDto? by) => new(Match(reason: reason), Me, Ana, null, null, Start, by, 0);

        Assert.Equal("Still linked", OnlineText.Ending(Detail(null, Ana), Me.Id));
        Assert.Equal("Ended normally", OnlineText.Ending(Detail(MatchEndReason.Clean, null), Me.Id));
        Assert.Equal("Ended normally (you)", OnlineText.Ending(Detail(MatchEndReason.Clean, Me), Me.Id));
        Assert.Equal("A connection dropped (Ana)", OnlineText.Ending(Detail(MatchEndReason.Disconnect, Ana), Me.Id));
    }

    [Fact]
    public void Records_Count_Matches_And_Rounds()
    {
        var record = new PlayerRecordDto(GameKeys.Tetris, "Tetris", 1, 0, 0, 5, 3, Start);

        Assert.Equal("1W 0L 0D", OnlineText.Tally(record.Wins, record.Losses, record.Draws));
        Assert.StartsWith("1 match, rounds 5-3, last played Dec 2", OnlineText.Details(record));
        Assert.StartsWith("3 matches,", OnlineText.Details(record with { Losses = 2 }));
    }
}
